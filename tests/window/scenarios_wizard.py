"""Scenarios of the guided procedure: someone reads its pages, does what they say and presses «Prosegui». See walker.py."""

import json
import math
import time

import laboratory
import simulator
from laboratory import bad_events, get_ready, is_quiet, make_printer, take_port, WindowDriver
from pictures import make_gray_picture
from scenarios_basic import COLORS_SVG, number_of, STAR_SVG, wait_drawn, write_drawing
from scenarios_firmware import LEVELING_CFG
from scenarios_motors import heights_of
from scenarios_resume import Bench, CENTER, LINES_SVG
from walker import TURN, Walker

# The trial line does not come from a file: the simulator takes it for a mistake
TRIAL = "DRAGGED: penna trascinata sul foglio fuori dal disegno"

KNOWN = {"KnownPrinter": "127.0.0.1"}

FIRST_TIME = [
    "Welcome", "ChooseDrawing", "ChooseTip", "ChoosePaper", "TurnPaper", "ChooseSize", "PlaceDrawing", "WatchSimulation",
    "MountHolder", "MoveByHand", "TakePenOff", "TurnOn", "FreeBed", "TurnCameraOff", "CheckPrinter", "ReadReport",
    "PreparePlotter", "StayClose", "HomeAxes", "JudgeHome", "FixSheet", "MakeRoom", "MountPen", "TightenPen", "TakeCapOff",
    "ChoosePoint", "AlignTip", "LowerFar", "LowerNear", "LowerTouch", "PressMore", "RegisterContact", "TryPen", "JudgeTrial",
    "RunOutline", "JudgeOutline", "OfferDryRun", "LastLook", "WatchFirstLines", "Finished", "TakeSheet", "WhatNext", "PutPenAway",
]


class Guided(Bench):
    """A printer that stays on, and a window that opens on the guided procedure with someone who follows it."""

    def __init__(self, preferences=None, speedup=60, answers=None, is_guided=True, is_ready=True, **printer_options):
        self.is_guided = is_guided
        self.walker = None
        self.answers = answers or {}
        saved = {"StartsWithWizard": is_guided, **(KNOWN if preferences is None else preferences)}
        super().__init__(saved, speedup, is_ready, **{"height": 30.0, **printer_options})

    def open(self, preferences=None, is_ready=True, file=None):
        window = WindowDriver(
            data_folder=self.folder, printer=self.address, preferences=preferences, is_guided=self.is_guided, file=file)
        self.window = window
        if self.is_guided:
            window.wait_until(lambda state: state["wizard"] is not None, 20, "apertura della procedura guidata")
        if is_ready:
            window.wait_until(lambda state: state["link"] == "Ready" and state["mode"] != "", 30, "collegamento")
        if self.walker is None:
            self.walker = Walker(window, self.printer, self.answers)
        self.walker.window = window
        return window

    def saved(self, name):
        path = self.file(name)
        return json.loads(path.read_text(encoding="utf-8")) if path.exists() else None

    def check_end(self, check):
        check.equal(dangers(self.printer), [], "nessun evento pericoloso")
        check.equal(self.window.do("log").count("box"), 0, "nessun errore imprevisto")


def dangers(printer):
    return [event for event in bad_events(printer) if event != TRIAL]


def lines_of_job(printer, start=0):
    return [line for line in printer.ink[start:] if line[3]]


def trial_lines(printer):
    """Each line made to see how the pen writes: where it begins, where it ends and its height."""
    lines = []
    for begin, end, height, is_job in printer.ink:
        if is_job:
            continue
        if lines and math.dist(lines[-1][1], begin) < 0.05:
            lines[-1] = (lines[-1][0], end, height)
        else:
            lines.append((begin, end, height))
    return lines


def go_past_obstacles(walker):
    """The motors may have been turned off at the end of a job: the page that turns them on again comes first."""
    page = walker.look()
    while page["isObstacle"]:
        walker.press("BtnWizardNext")
        page = walker.wait_until(lambda seen: not seen["isObstacle"], 40, "ostacolo superato")
    return page


def chosen(page):
    return [choice["name"] for choice in page["choices"] if choice["isChosen"]]


def ui_guided_first_day(check):
    """The first time, from the first page to the last one, on the printer most similar to the real one."""
    options = {
        "is_creality": True, "turns_off_motors": True, "motors_start": 4, "printer_cfg": LEVELING_CFG, "pen_mounted": False, "height": 40.0,
    }
    with Guided({}, answers={"WhatNext": "Torno a stampare in 3D"}, **options) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        original = dict(printer.config)
        page = walker.look()
        check.equal(page["step"], "Welcome", "si apre da sola, alla prima pagina")
        check.equal(chosen(page), ["È la prima volta"], "con tutti i controlli")
        check.equal(window.do("visible", "BtnMain"), "False", "il resto della finestra non si vede")

        page = walker.walk("ReadReport")
        check.equal(page["title"], "Va bene per la penna", "il controllo della stampante")
        if laboratory.is_published:
            check(window.do("press", "BtnWizardCopyReport").startswith("BLOCKED"), "gli appunti di chi sta lavorando non si toccano")
        else:
            window.press("BtnWizardCopyReport")
            check.contains(window.do("copied"), "forced_leveling", "il rapporto si copia")
        check(bench.file("controllo_stampante.txt").exists(), "ed è anche in un file")

        walker.walk("HomeAxes")
        lowest = printer.height
        walker.walk("JudgeHome")
        check(printer.height >= lowest, f"azzerando la testina sale soltanto, da {lowest} a {printer.height}")
        check.equal(printer.pen_mounted, False, "senza la penna")

        page = walker.walk("PressMore")
        check.equal((chosen(page), page["canGoOn"]), ([], False), "com'è fissata la penna lo deve dire l'utente")
        walker.walk("RunOutline")
        check.equal(len(lines_of_job(printer)), 0, "finora nessun disegno")
        check.equal(len(trial_lines(printer)), 1, "solo la lineetta di prova")
        walker.walk("LastLook")
        check.equal(len(lines_of_job(printer)), 0, "il contorno non tocca il foglio")

        walker.walk("Finished")
        check(len(lines_of_job(printer)) > 5, "il disegno è sul foglio")
        check(all(abs(height + 0.3) < 0.03 for height in heights_of(printer)), f"la penna elastica preme di 0,3 mm: {heights_of(printer)}")

        page = walker.walk("Goodbye")
        check.equal(page["text"], "La stampante è di nuovo pronta per stampare in 3D.", "l'ultima pagina")
        for name in ("sensorless.cfg", "printer.cfg"):
            check.equal(printer.config[name], original[name], f"{name} identico a prima")
        check.equal([step for step in FIRST_TIME if step not in walker.steps], [], "tutti i passi della prima volta")
        check(len(walker.pages) >= 44, f"tanti piccoli passi: {len(walker.pages)}")

        walker.press("BtnWizardNext")
        state = window.wait_until(lambda s: s["wizard"] is None, 10, "chiusa")
        check(state["title"] != "", "torna la finestra completa")
        bench.check_end(check)
        bench.leave()
        saved = bench.saved("settings.json")
        check.equal(saved["KnownPrinter"], "127.0.0.1", "la stampante è conosciuta")
        check.equal(saved["IsHolderElastic"], True, "e anche il portapenna")
        check.equal(saved["StartsWithWizard"], True, "la prossima volta si riapre da sola")
        check.equal(bench.saved("wizard.json"), None, "e non c'è niente da riprendere")

        printer.pen_mounted = False
        bench.open()
        page = walker.look()
        check.equal(page["step"], "Welcome", "si ricomincia dalla prima pagina")
        check.equal(chosen(page), ["L'ho già fatto"], "senza i controlli della prima volta")


def ui_guided_again(check):
    """With a printer already known and its height already registered only a few pages are left. Then another copy, and another drawing."""
    star = write_drawing("stella_guidata.svg", STAR_SVG)
    answers = {"WhatNext": ["Un'altra copia", "Un altro disegno"]}
    with Guided({**KNOWN, "LastFile": str(star)}, answers=answers, is_guided=False) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        get_ready(window, printer, tip=CENTER)
        window.press("BtnWizard")
        check.equal(walker.look()["step"], "Welcome", "si apre dal pulsante in alto")

        walker.walk("Finished")
        first = list(walker.steps)
        for step in ("HomeAxes", "MountPen", "RegisterContact", "TryPen", "PreparePlotter"):
            check(step not in first, f"{step} non serve")
        check("KeepPen" in first, "chiede se la penna è la stessa")
        check(len(first) <= 17, f"pochi passi: {len(first)}")
        ink = len(printer.ink)

        walker.walk("WhatNext")
        walker.turn()
        page = walker.arrive("FixSheet")
        check.equal(page["title"], "Metti un foglio nuovo", "un'altra copia: serve solo il foglio")
        start = len(walker.pages)
        walker.walk("Finished")
        check.equal(walker.steps[start:], ["FixSheet", "LastLook", "WatchFirstLines", "Finished"], "e si disegna subito")
        check.equal(len(printer.ink), 2 * ink, "le stesse linee un'altra volta")

        walker.answer(ChooseDrawing="Un esempio", ChooseSample="Righello", KeepPen="No, la cambio o l'ho spostata")
        walker.walk("WhatNext")
        walker.turn()
        walker.arrive("ChooseDrawing")
        start = len(walker.pages)
        walker.walk("Finished")
        second = walker.steps[start:]
        check("ChooseSample" in second, "un altro disegno, fra gli esempi")
        check(second.index("KeepPen") < second.index("HomeAxes") < second.index("MountPen") < second.index("RegisterContact"),
              f"con un'altra penna si azzera e si registra di nuovo: {second}")
        check.contains(window.eval("_source.Path"), "righello_100mm.svg", "è quello scelto")
        walker.walk("Goodbye")
        bench.check_end(check)


def ui_guided_colors(check):
    """One pen for each color: the pages say which one to mount, and at the end nothing is missing."""
    path = write_drawing("colori_guidati.svg", COLORS_SVG)
    with Guided({**KNOWN, "LastFile": str(path)}, answers={"ChoosePens": "Una penna per colore"}) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        walker.walk("ChooseTip")
        pens = [name.strip() for name in window.eval("ChosenPen.Name").split(",")]
        walker.walk("Goodbye")
        titles = [page["title"] for page in walker.pages]
        mounted = [title.partition(": ")[2] for title in titles if title.startswith("Monta la penna: ")]
        check.equal(mounted[:1], pens, "la prima penna è quella scelta")
        check.equal(len(mounted), number_of(window, "Pens"), "una pagina per ogni penna")
        check.equal(len(set(mounted)), len(mounted), "tutte diverse")
        check.equal(titles.count("Questo colore è fatto"), len(mounted) - 1, "fra una e l'altra si cambia")
        check.equal(titles.count("Disegno completato!"), 1, "e alla fine è completo")
        check.equal(titles.count("Dove tocca la penna nuova?"), len(mounted) - 1, "per ogni penna nuova chiede dove tocca")
        check.equal(window.eval("IsSheetComplete"), "True", "sul foglio ci sono tutti i colori")
        bench.check_end(check)


def ui_guided_series(check):
    """Six place cards on the tray, which holds four: two sheets, and the pen is not touched in between."""
    names = ["Anna", "Bruno", "Carla", "Dino", "Elena", "Franco"]
    answers = {
        "ChooseDrawing": "Un testo", "ChooseLetters": "Un carattere di Windows", "ChooseSeries": "Ogni riga è un biglietto",
        "ChoosePaper": "Vassoio",
    }
    with Guided(answers=answers) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker

        def write_names():
            window.set("TxtWizardWords", "\n".join(names))
            wait_drawn(window)

        walker.acts["WriteText"] = write_names
        page = walker.walk("ChooseLetters")
        check.contains(page["hint"], "mm", "dice quanto sono alte le lettere")
        walker.walk("ChooseSeries")
        font = window.eval("_text.Font")
        check(font not in ("null", ""), f"il carattere scelto: {font}")
        page = walker.walk("ChooseSize")
        check.equal(window.eval("_options.CopyCount"), "4", "il vassoio ne tiene quattro")
        check.equal(window.eval("SheetCount"), "2", "servono due fogli")
        page = walker.walk("FixSheet")
        check.equal(page["title"], "Metti il vassoio", "la pagina parla del vassoio")
        page = walker.walk("Finished")
        check.equal(page["title"], "Foglio 1 di 2 completato", "il primo foglio")
        check.contains(page["text"], "da «Elena» a «Franco»", "dice che cosa viene dopo")
        first = len(lines_of_job(printer))
        start = len(walker.pages)
        walker.turn()
        walker.arrive("SwapSheet")
        page = walker.walk("Finished")
        check.equal(walker.steps[start:], ["SwapSheet", "LastLook", "WatchFirstLines", "Finished"], "fra i due si cambia solo il foglio")
        check.equal(page["title"], "Serie completata!", "il secondo foglio")
        check(first < len(lines_of_job(printer)) < 2 * first, "sul secondo ci sono i due biglietti rimasti")
        walker.walk("Goodbye")
        bench.check_end(check)


def ui_guided_stop(check):
    """A drawing paused, stopped and gone on with, without ever leaving the pages."""
    path = write_drawing("righe_guidate.svg", LINES_SVG)
    with Guided({**KNOWN, "LastFile": str(path)}) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        walker.walk("WatchFirstLines")
        printer.speedup = 12
        page = walker.arrive("WatchFirstLines")
        check.contains(page["job"], "Disegno in corso", "a che punto è")
        height = printer.height
        walker.press("BtnWizardHeavier")
        window.wait_until(is_quiet, 20, "pressione")
        time.sleep(1)
        check(printer.ink[-1][2] < height + 0.001 or printer.height != height, "la pressione si corregge")
        walker.turn()
        page = walker.arrive("WatchDrawing")
        check.equal(page["canGoOn"], False, "si va avanti da soli alla fine")
        check.equal(page["canGoBack"], False, "e non si torna indietro")

        window.wait_until(lambda s: float(window.eval("_session.Run.Progress")) > 25, 60, "un quarto del disegno")
        walker.press("BtnWizardPause")
        page = walker.wait_until(lambda seen: seen["title"] == "Il disegno è in pausa", 20, "pausa")
        check(printer.height > 5, f"la penna è sollevata: {printer.height}")
        walker.press("BtnWizardPause")
        walker.wait_until(lambda seen: seen["title"] == "Sta disegnando", 20, "ripresa")

        walker.press("BtnWizardStop")
        state = window.wait_until(lambda s: s["question"] != "", 10, "domanda")
        check.equal(state["question"], "Interrompere il disegno?", "prima chiede conferma")
        window.press("BtnConfirm")
        page = walker.arrive("Stopped")
        check.equal(chosen(page), ["Riprendi da dove si è fermato"], "propone di riprenderlo")
        check.contains(page["hint"], "riprende dal tratto", "dice da dove")
        done = len(lines_of_job(printer))

        printer.speedup = 60
        start = len(walker.pages)
        walker.walk("LastLook")
        check.equal(walker.steps[start:], ["Stopped", "FixSheet", "LastLook"], "per riprenderlo c'è solo il foglio da guardare")
        check.contains(" ".join(walker.pages[-1]["points"]), "riprende dal tratto", "l'ultimo sguardo dice da dove")
        walker.walk("Finished")
        check(len(lines_of_job(printer)) > done, "il resto è sul foglio")

        walker.walk("Goodbye")
        bench.check_end(check)


def ui_guided_closed(check):
    """The program is closed in the middle of the drawing, and later the computer goes off: every time it is found again where it was."""
    path = write_drawing("righe_chiuse.svg", LINES_SVG)
    with Guided({**KNOWN, "LastFile": str(path)}) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        walker.walk("LowerNear")
        bench.crash()
        window = bench.open()
        page = walker.look()
        check.equal(page["step"], "LowerNear", "dopo un guasto si riparte dallo stesso passo")
        check(page["path"][0].endswith("Done"), "con quelli già fatti")

        walker.walk("WatchFirstLines")
        printer.speedup = 6
        walker.turn()
        walker.arrive("WatchDrawing")
        question = bench.leave()
        check.contains(question, "continua il lavoro da sola", "chiudendo dice che cosa succede")
        window = bench.open()
        page = walker.look()
        check.equal(page["step"], "WatchDrawing", "riaperta durante il disegno")
        check.contains(page["job"], "Disegno in corso", "si vede a che punto è")
        printer.speedup = 200
        walker.walk("Finished")

        # As if the drawing had been stopped while nobody was looking
        walker.answer(WhatNext="Un'altra copia")
        walker.walk("WatchFirstLines")
        printer.speedup = 6
        time.sleep(2)
        bench.crash()
        printer.shutdown("prova")
        window = bench.open(is_ready=False)
        page = walker.arrive("Stopped", timeout=40)
        check.contains(page["text"], "Klipper", "dice perché si è fermato")
        printer.speedup = 200
        walker.walk("Goodbye")
        check.contains(" ".join(walker.steps[-12:]), "RegisterContact", "dopo un riavvio l'altezza si registra di nuovo")
        bench.check_end(check)


def ui_guided_file(check):
    """The program is opened from a drawing: what had been chosen for the one of before is not kept, unless it is being drawn."""
    lines = write_drawing("righe_di_ieri.svg", LINES_SVG)
    star = write_drawing("stella_di_oggi.svg", STAR_SVG)
    with Guided({**KNOWN, "LastFile": str(lines)}) as bench:
        printer, walker = bench.printer, bench.walker
        walker.walk("LowerNear")
        bench.leave()

        window = bench.open(file=star)
        page = walker.arrive("Welcome")
        check.equal(page["canGoBack"], False, "un altro disegno: si ricomincia")
        check.equal([place for place in page["path"] if place.endswith("Done")], [], "e niente è già fatto")
        wait_drawn(window)
        check.contains(window.eval("_source.Path"), star.name, "il disegno è quello aperto")
        page = walker.walk("ChooseTip")
        check.equal(walker.steps[-2:], ["ChooseDrawing", "ChooseTip"], "la pagina del disegno si vede")
        walker.walk("WatchFirstLines")
        printer.speedup = 6
        walker.turn()
        walker.arrive("WatchDrawing")
        bench.leave()

        window = bench.open(file=lines)
        page = walker.arrive("WatchDrawing")
        check.contains(page["job"], "Disegno in corso", "prima si finisce quello che è sul foglio")
        check.contains(window.eval("_source.Path"), lines.name, "quello aperto aspetta")
        printer.speedup = 200
        walker.answer(WhatNext="Un altro disegno")
        page = walker.walk("Finished")
        check.equal(page["title"], "Disegno completato!", "il primo è finito")
        walker.walk("WhatNext")
        walker.turn()
        page = walker.arrive("ChooseDrawing")
        check.contains(window.eval("_source.Path"), lines.name, "poi tocca a quello aperto")
        ink = len(lines_of_job(printer))
        walker.walk("Goodbye")
        check(len(lines_of_job(printer)) > ink, "che si disegna su un foglio nuovo")
        bench.check_end(check)


def ui_guided_obstacles(check):
    """Whatever is lost on the way, the pages bring the user back to where it is made again, and say why."""
    with Guided() as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        walker.walk("LowerNear")

        bench.server.close()
        page = walker.wait_until(lambda seen: seen["isObstacle"], 30, "rete persa")
        check.equal((page["step"], page["title"]), ("LowerNear", "La stampante non risponde"), "senza rete aspetta")
        check.equal((page["canGoOn"], page["isWaiting"], page["tool"]), (False, True, "Address"), "e lascia cambiare indirizzo")
        bench.server.start()
        page = walker.wait_until(lambda seen: not seen["isObstacle"], 30, "rete tornata")
        check.equal(page["title"], "Adesso più piano", "poi continua da dov'era")

        printer.gcodes["cubo.gcode"] = b"G28 X Y\n" + b"G4 P1000\n" * 400
        printer.by_hand("SDCARD_PRINT_FILE FILENAME=cubo.gcode")
        page = walker.wait_until(lambda seen: seen["isObstacle"], 30, "lavoro d'altri")
        check.contains(page["text"], "cubo.gcode", "dice che cosa sta facendo la stampante")
        printer.by_hand("SDCARD_RESET_FILE")
        page = walker.wait_until(lambda seen: not seen["isObstacle"], 30, "lavoro finito")
        if printer.turns_off_motors:
            check.equal(page["step"], "HomeAxes", "a fine lavoro ha spento i motori: gli assi si azzerano di nuovo")
            check.contains(page["news"], "ha spento i motori", "e dice perché")
        else:
            check.equal(page["step"], "ChoosePoint", "la testina è stata spostata: torna sopra il punto")
            check.contains(page["news"], "Un altro lavoro", "e dice perché")

        walker.walk("LowerNear")
        printer.by_hand("M84")
        page = walker.wait_until(lambda seen: seen["step"] == "HomeAxes", 30, "motori spenti")
        check.contains(page["news"], "La penna può restare montata", "senza posizione si azzerano gli assi, con la penna al suo posto")

        walker.walk("TryPen")
        time.sleep(16)  # Until then the moves are taken for the end of the registration
        printer.by_hand("G91\nG1 X20 F6000\nG90")
        page = walker.wait_until(lambda seen: seen["isObstacle"], 40, "mossa da altri")
        check.equal(page["title"], "L'altezza è ancora giusta?", "se qualcun altro la muove lo chiede")
        walker.press("BtnWizardSecond")
        page = walker.arrive("ChoosePoint")
        check.contains(page["news"], "Registriamo di nuovo", "con No la registra di nuovo")

        walker.walk("RunOutline")
        printer.by_hand("M84")
        time.sleep(3)
        check.equal(walker.look()["isObstacle"], False, "con l'altezza registrata i motori spenti non fermano niente")
        walker.walk("OfferDryRun")

        printer.shutdown("MCU 'mcu' shutdown: Timer too close")
        page = walker.wait_until(lambda seen: seen["isObstacle"], 30, "Klipper fermo")
        check.equal((page["step"], page["title"]), ("OfferDryRun", "La stampante si è fermata"), "se Klipper si ferma lo dice")
        check.contains(page["text"], "Timer too close", "e dice perché")
        walker.press("BtnWizardNext")
        page = walker.wait_until(lambda seen: seen["step"] == "HomeAxes", 60, "Klipper ripartito")
        check(page["news"] != "", "e riporta ad azzerare gli assi")
        walker.walk("Goodbye")
        bench.check_end(check)


def ui_guided_trial(check):
    """The line that shows how the pen writes, until it is right. Then the outline is not where it should be."""
    answers = {
        "PressMore": "La penna è fissata rigida",
        "JudgeTrial": ["È chiara o interrotta", "È chiara o interrotta", "È troppo marcata", "Non ha scritto niente"],
        "JudgeOutline": ["Passa sul nastro o sui fermi", "È spostata rispetto al foglio"],
        "OfferDryRun": "Sì, proviamolo",
    }
    with Guided(answers=answers) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        walker.walk("JudgeTrial")
        for count, height in ((2, -0.1), (3, -0.2), (4, -0.1)):
            walker.turn()
            page = walker.wait_until(lambda seen: seen["canGoOn"], 30, "altra lineetta")
            lines = trial_lines(printer)
            check.equal(len(lines), count, "ogni risposta ne fa un'altra")
            check(abs(lines[-1][2] - height) < 0.011, f"alla nuova altezza: {lines[-1][2]} invece di {height}")
            check.contains(page["message"], "a destra di quella di prima", "dice dove guardare")
        walker.turn()
        page = walker.arrive("ChoosePoint")
        check.contains(page["news"], "non arrivava alla carta", "se non scrive si torna ad abbassarla")

        walker.walk("JudgeOutline")
        walker.turn()
        page = walker.arrive("PlaceDrawing", "ChooseSize")
        check.contains(page["news"], "Sposta o riduci", "se passa sul nastro si sposta il disegno")
        window.do("drag", 130, 130, 110, 120)
        wait_drawn(window)
        page = walker.look()
        check(not page["news"].startswith("A 40 mm"), "il disegno si trascina")
        shift = window.eval("_options.Shift")
        check(shift != "(0.00, 0.00)", f"ed è spostato: {shift}")
        walker.walk("RunOutline")
        check("LowerTouch" not in walker.steps[walker.steps.index("PlaceDrawing", 20):], "l'altezza è ancora buona")

        walker.walk("JudgeOutline")
        walker.turn()
        walker.arrive("ChoosePoint")
        page = go_past_obstacles(walker)
        check.contains(page["news"], "un punto preciso", "se è spostata si tocca di nuovo il foglio")
        ink = len(lines_of_job(printer))
        walker.walk("LastLook")
        check("OfferDryRun" in walker.steps, "la prova in aria si può fare")
        check.equal(len(lines_of_job(printer)), ink, "e non tocca il foglio")
        walker.walk("Goodbye")
        bench.check_end(check)


def ui_guided_wrong_home(check):
    """The head has gone down: the pen must not be mounted. The procedure goes back to the check."""
    with Guided({}, pen_mounted=False) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker

        def stop_while_homing():
            walker.walk("HomeAxes")
            printer.speedup = 1
            walker.press("BtnWizardNext")
            walker.wait_until(lambda seen: seen["isWaiting"], 10, "azzeramento")
            time.sleep(0.5)
            window.press("BtnEmergencyStop")
            page = walker.wait_until(lambda seen: seen["isObstacle"] and seen["canGoOn"], 30, "arresto")
            check.equal((page["step"], page["title"]), ("HomeAxes", "La stampante si è fermata"), "l'arresto di emergenza")
            printer.speedup = 60
            walker.press("BtnWizardNext")
            page = walker.wait_until(lambda seen: seen["step"] == "JudgeHome" and not seen["isObstacle"], 30, "riavvio")
            check.equal(page["title"], "Stava scendendo?", "prima di riprovare chiede perché è stata fermata")

        stop_while_homing()
        walker.press("BtnWizardSecond")
        check.contains(walker.arrive("StopHere")["text"], "Non montare la penna", "se scendeva ci si ferma")
        stop_while_homing()
        walker.press("BtnWizardNext")
        check.equal(walker.arrive("HomeAxes")["title"], "Azzeriamo gli assi", "se no si riprova")
        check.equal(bench.saved("settings.json")["KnownPrinter"], None, "ma ancora non è conosciuta")

        walker.walk("JudgeHome")
        walker.press("BtnWizardSecond")
        page = walker.arrive("StopHere")
        check.contains(page["text"], "Non montare la penna", "dice di fermarsi")
        start = len(walker.pages)
        walker.walk("JudgeHome")
        check.equal(walker.steps[start:start + 4], ["StopHere", "CheckPrinter", "ReadReport", "StayClose"], "e si torna al controllo")
        check.equal(bench.saved("settings.json")["KnownPrinter"], None, "finché scende la stampante non è conosciuta")
        walker.walk("FixSheet")
        bench.check_end(check)
        bench.leave()
        check.equal(bench.saved("settings.json")["KnownPrinter"], "127.0.0.1", "quando va bene sì")


def ui_guided_custom_printer(check):
    """A printer with a Home Z of its own, which the user wants to use as it is. The height of the paper is lost with its motors, that are
    turned off after the outline: everything is made again once, and not the outline."""
    custom = simulator.SENSORLESS.replace("PRES_CHECK", "G4 P10").replace("    _HOME_Z\n", "    SET_KINEMATIC_POSITION Z=20\n")
    with Guided(sensorless=custom, height=12.0, turns_off_motors=True) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        page = walker.walk("PreparePlotter")
        check.equal(page["second"], "La uso com'è", "si può usare com'è")
        walker.press("BtnWizardSecond")
        page = walker.arrive("HomeAxes")
        check.equal(page["title"], "Azzera gli assi dal suo schermo", "il programma non la azzera da solo")
        check.equal(page["canGoOn"], False, "aspetta che lo faccia l'utente")
        printer.by_hand("G28")
        page = walker.wait_until(lambda seen: seen["canGoOn"], 60, "assi azzerati")
        check.equal(page["step"], "HomeAxes", "e poi si va avanti")

        walker.acts["HomeAxes"] = lambda: printer.by_hand("G28")
        page = walker.walk("JudgeOutline")
        time.sleep(1)
        check.equal(walker.look()["step"], "JudgeOutline", "la domanda sul contorno aspetta anche se la stampante ha dimenticato tutto")
        walker.turn()
        page = walker.arrive("HomeAxes")
        check.contains(page["news"], "ha spento i motori", "poi dice che cosa si rifà")
        walker.walk("Finished")
        check.equal(walker.steps.count("RunOutline"), 1, "il contorno non si ripete")
        check.equal(walker.steps.count("RegisterContact"), 2, "l'altezza si registra una volta in più")
        walker.walk("Goodbye")
        check(len(lines_of_job(printer)) > 0, "fino al disegno")
        bench.check_end(check)


def ui_guided_no_printer(check):
    """The address is wrong: from the page it can be written again, or the printer can be looked for."""
    nobody = f"127.0.0.1:{take_port()}"
    other, other_server, other_address = make_printer(60, name="Altra")
    with Guided({**KNOWN, "PrinterAddress": nobody}, is_ready=False) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        try:
            walker.walk("TurnOn")
            page = walker.wait_until(lambda seen: seen["tool"] == "Address", 30, "non risponde")
            check.equal(page["title"], "Accendi la stampante", "aspetta che si accenda")
            check.equal(page["canGoOn"], False, "e non lascia andare avanti")

            window.set("TxtWizardAddress", "192.168.1")
            walker.press("BtnWizardConnect")
            check.contains(window.do("get", "TxtWizardAddressProblem"), "Indirizzo incompleto", "un indirizzo sbagliato si vede subito")
            check.equal(walker.look()["canGoOn"], False, "e ancora non si va avanti")

            window.do("nearby", f"{bench.address},{other_address}")
            walker.press("BtnWizardSearch")
            window.wait_until(lambda s: window.do("get", "BtnWizardSearch") == "Cercala nella rete", 30, "fine della ricerca")
            walker.press(f"SparkX-i7 · {bench.address}")
            page = walker.arrive("FreeBed", timeout=30)
            check.equal(window.eval("_session.Address"), bench.address, "la stampante scelta fra quelle trovate")
            walker.walk("HomeAxes")
            check.equal(other.commands, [], "all'altra non è stato chiesto niente")
            bench.check_end(check)
        finally:
            other_server.close()


def ui_guided_choices(check):
    """What is chosen on the pages of the drawing and of its sheet is what the rest of the window has."""
    photo = write_drawing("sfumatura_guidata.png", "")
    photo.write_bytes(make_gray_picture(235, spot=30))
    square = write_drawing(
        "quadrato_guidato.svg",
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><rect x="2" y="2" width="6" height="6"/></svg>')
    answers = {
        "ChooseDrawing": "Un file…", "ChooseTip": "Penna a sfera", "ChooseStyle": "Tratteggio", "ChooseDetail": "Tanti",
        "ChoosePaper": "Altra misura", "TurnPaper": "In piedi", "ChooseCopies": "Riempi il foglio",
    }
    with Guided(answers=answers) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker

        def write_sizes():
            window.set("TxtWizardPaperW", "210")
            window.set("TxtWizardPaperH", "148")
            check.equal(walker.look()["tool"], "Paper", "le misure si scrivono anche se sono quelle di un A5")
            wait_drawn(window)

        def make_small():
            window.do("slider", "SliderWizardSize", 40)
            wait_drawn(window)

        walker.acts.update(ChoosePaper=write_sizes, ChooseSize=make_small)
        window.do("nextpath", photo)
        page = walker.walk("ChooseTip")
        check("ChoosePens" not in walker.steps, "un'immagine non ha penne da scegliere")
        page = walker.walk("ChooseDetail")
        check.equal(window.eval("_options.Style"), "Hatching", "lo stile")
        walker.walk("ChoosePaper")
        check.equal((window.eval("_options.Tip"), window.eval("_options.Threshold")), ("Fine", "20"), "la punta e i particolari")
        walker.walk("ChooseSize")
        check.equal((window.eval("_settings.PaperWidth"), window.eval("_settings.PaperHeight")), ("148", "210"), "il foglio, messo in piedi")
        walker.walk("ChooseCopies")
        check.equal(window.eval("_options.SizePercent"), "40", "la dimensione")
        page = walker.walk("WatchSimulation")
        copies = int(window.eval("_options.CopyCount"))
        check(copies > 2, f"il foglio è pieno: {copies} copie")
        check(window.eval("_simulatedSeconds") != "null", "la simulazione parte da sola")

        # Changing his mind: one copy, as large as before
        walker.press("Le copie")
        walker.answer(ChooseCopies="Una sola")
        walker.walk("WatchSimulation")
        check.equal((window.eval("_options.CopyCount"), window.eval("_options.SizePercent")), ("1", "40"), "una sola, come prima")

        # Another drawing is taken as long as nothing has been done for it on the printer
        check.equal(window.do("drop", square), "ok", "si può ancora cambiare disegno")
        walker.arrive("ChooseDrawing")
        check.contains(window.eval("_source.Path"), "quadrato_guidato.svg", "quello trascinato")
        walker.walk("FreeBed")
        check("ChooseFill" in walker.steps, "ha una forma da riempire")
        check.equal(window.do("drop", photo), "refused", "da qui in poi non più")
        bench.check_end(check)


def ui_guided_pages(check):
    """All the pages in the smallest window, with both themes, and on a whole screen: nothing is cut, what has to be pressed is seen."""
    for theme, answers in (("Dark", {}), ("Light", {"OfferDryRun": "Sì, proviamolo", "WhatNext": "Torno a stampare in 3D"})):
        with Guided({"Theme": theme}, answers=answers, pen_mounted=False) as bench:
            window, walker = bench.window, bench.walker
            window.do("size", 1000, 640)

            def look_at_page(number, step):
                check.equal(window.do("texts"), "", f"{theme}, {step}: nessun testo tagliato")
                for button in ("BtnWizardLower", "BtnWizardStop", "BtnWizardForwards"):
                    if window.do("visible", button) == "True":
                        check.equal(window.do("inview", button), "True", f"{theme}, {step}: {button} si vede senza scorrere")
                window.render(f"passo_{theme}_{number:02d}_{step}")
                if theme == "Dark":
                    window.do("size", 1920, 1040)
                    check.equal(window.do("texts"), "", f"{step}: nessun testo tagliato a tutto schermo")
                    window.render(f"passo_schermo_{number:02d}_{step}")
                    window.do("size", 1000, 640)

            walker.picture = look_at_page
            walker.walk("Goodbye")
            check(len(walker.pages) >= 44, f"{theme}: {len(walker.pages)} pagine")
            scale = "Wizard.PanelContent.LayoutTransform.Value.M11"
            check.equal(window.eval(scale), "1", "i testi hanno la loro misura")
            window.do("size", 1920, 1040)
            check.equal(window.eval(scale), "1.3", "a tutto schermo sono più grandi: si leggono dalla stampante")
            bench.check_end(check)


def ui_guided_leave(check):
    """Leaving it, going back to it, beginning again: nothing is lost, and it opens by itself only for who wants it."""
    with Guided() as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        walker.walk("ChooseSize")
        walker.press("BtnWizardExit")
        state = window.state()
        check.equal(state["wizard"], None, "si esce")
        check.contains(state["message"], "Per riprendere", "dice come si torna")
        check.equal(window.do("visible", "BtnSimulate"), "True", "la finestra completa è tornata")
        check.equal(window.do("get", "BtnWizard"), "Procedura guidata", "con il pulsante in alto")

        window.do("slider", "SliderSize", 60)
        window.press("BtnWizard")
        page = walker.look()
        check.equal(page["step"], "ChooseSize", "si riprende da dov'era")
        check.equal(window.do("get", "SliderWizardSize"), "60", "con quello che è stato cambiato nel frattempo")

        time.sleep(TURN)
        window.press("BtnWizardNext")
        window.press("BtnWizardNext")
        time.sleep(0.3)
        check.equal(walker.look()["step"], "PlaceDrawing", "un doppio clic vale per uno")
        walker.press("BtnWizardBack")
        check.equal(walker.look()["step"], "ChooseSize", "indietro")
        walker.press("Il formato")
        check.equal(walker.look()["step"], "ChoosePaper", "e a un passo qualsiasi di quelli fatti")

        walker.press("BtnWizardRestart")
        check.equal(walker.look()["step"], "Welcome", "da capo")
        check.equal(window.do("enabled", "BtnWizardRestart"), "False", "una volta basta")

        walker.walk("ChooseTip")
        walker.press("BtnWizardExit")
        bench.leave()
        check.equal(bench.saved("settings.json")["StartsWithWizard"], False, "chi è uscito non la ritrova aperta")
        bench.is_guided = False
        window = bench.open()
        check.equal(window.state()["wizard"], None, "la volta dopo c'è la finestra completa")
        window.press("BtnWizard")
        check.equal(walker.look()["step"], "ChooseTip", "ma la procedura è rimasta dov'era")
        window.do("key", "", "F1")
        check.equal(window.do("visible", "Help"), "True", "la guida rapida si apre anche da qui")
        check(window.do("press", "BtnWizardNext").startswith("BLOCKED"), "e la copre")
        window.do("key", "", "Escape")
        check.equal((window.do("visible", "Help"), walker.look()["step"]), ("False", "ChooseTip"), "Esc chiude solo la guida")

        # In the middle of the drawing the rest of the window follows it, and then the procedure knows that it is done
        walker.walk("WatchFirstLines")
        printer.speedup = 6
        walker.turn()
        walker.arrive("WatchDrawing")
        walker.press("BtnWizardExit")
        state = window.wait_until(lambda s: s["wizard"] is None, 10, "uscita durante il disegno")
        check.equal(state["run"], "Running", "uscendo il disegno continua")
        check("BtnPause" in state["usable"], "con i comandi della finestra completa")
        printer.speedup = 200
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 90, "disegno finito")
        window.press("BtnWizard")
        check.equal(walker.arrive("Finished")["title"], "Disegno completato!", "e la procedura lo sa")
        walker.walk("Goodbye")
        bench.check_end(check)
