"""Scenarios of the window: files, drawing, pause, colors, texts, position on the sheet, against the simulated printer."""

import collections
import json
import math
import re
import time
import uuid
from pathlib import Path

from hidden_desktop import HiddenProcess
from laboratory import (
    bad_events, exe, get_ready, home, is_quiet, lab, lab_window, make_printer, prepare_plotter, render_folder,
    samples, start_drawing, touch, WindowDriver,
)
from pictures import make_gray_picture, make_photo

STAR_SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 170 120">
<path d="M10 10 L160 10 L160 110 L10 110 Z"/>
<path d="M30 30 L140 30 M30 45 L140 45 M30 60 L140 60"/>
<circle cx="85" cy="85" r="15"/>
</svg>"""


def write_drawing(name, content):
    folder = lab / "data" / "disegni"
    folder.mkdir(parents=True, exist_ok=True)
    path = folder / name
    if isinstance(content, bytes):
        path.write_bytes(content)
    else:
        path.write_text(content, encoding="utf-8")
    return path


def ui_pause_resume_cancel(check):
    star = write_drawing("stella.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=8) as (window, printer, server):
        printer.speedup = 200
        get_ready(window, printer)
        state = window.state()
        check.equal(state["title"], "Tutto pronto", "titolo quando è pronto")
        printer.speedup = 8
        question = start_drawing(window)
        check.contains(question, "stella.svg", "la domanda dice che file si disegna")
        state = window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 15, 40, "disegno avviato")
        check("BtnPause" in state["usable"], "Pausa utilizzabile durante il disegno")
        check("BtnMain" not in state["usable"], "il pulsante principale sparisce durante il disegno")
        window.press("BtnPause")
        state = window.wait_until(lambda s: s["run"] == "Paused" and s["activity"] == "null", 20, "pausa")
        check.equal(state["title"], "Disegno in pausa", "titolo in pausa")
        # Between two strokes the pen is already 3 mm above the paper when the pause arrives
        check(9.5 < printer.height < 13.5, f"in pausa la penna si alza di 10 mm: {printer.height}")
        ink_at_pause = len(printer.ink)
        time.sleep(1)
        check.equal(len(printer.ink), ink_at_pause, "in pausa non disegna")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        window.wait_until(lambda s: (s["progress"] or 0) > 40, 40, "avanza dopo la ripresa")
        window.press("BtnCancel")
        state = window.wait_until(lambda s: s["question"] != "", 5, "domanda di interruzione")
        check.equal(state["question"], "Interrompere il disegno?", "domanda di interruzione")
        window.press("BtnDecline")
        state = window.wait_until(lambda s: s["question"] == "", 5, "domanda chiusa")
        check.equal(state["run"], "Running", "con Continua il disegno va avanti")
        window.press("BtnCancel")
        window.wait_until(lambda s: s["question"], 5, "domanda di interruzione")
        window.press("BtnConfirm")
        state = window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 25, "interrotto")
        check.equal(state["title"], "Disegno interrotto", "titolo dopo l'interruzione")
        check(printer.height > 5, f"penna sollevata dopo l'interruzione: {printer.height}")
        content = window.do("get", "BtnResumeDrawing")
        check.contains(content, "Riprendi dal tratto", "pulsante di ripresa")
        printer.speedup = 60
        window.do("open", "CardDraw", "yes")
        window.press("BtnResumeDrawing")
        state = window.wait_until(lambda s: s["question"], 5, "domanda di ripresa")
        check.equal(state["question"], "Riprendere il disegno?", "domanda di ripresa")
        window.press("BtnConfirm")
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato dopo la ripresa")
        check.contains(state["message"], "Disegno completato", "messaggio finale")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        check.equal(printer.filament_sensor_enabled, True, "sensore del filamento riattivato")


def ui_no_contact(check):
    star = write_drawing("stella2.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        prepare_plotter(window)
        state = home(window)
        check.equal(state["main"], "Registra contatto", "dopo l'Home si registra il contatto")
        for button in ("BtnOutline", "BtnDryRun"):
            window.do("open", "CardDraw", "yes")
            check.equal(window.do("enabled", button), "False", f"{button} spento senza contatto")
            check.contains(window.do("tooltip", button), "altezza del foglio", f"{button} spiega perché")
        check.equal(window.do("enabled", "BtnSave"), "True", "il G-code si può salvare senza stampante")
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["question"], 5, "domanda: la punta tocca?")
        check.equal(state["question"], "La punta sta toccando il foglio?", "avviso se la penna non è mai scesa")
        window.press("BtnDecline")
        time.sleep(0.5)
        check.equal(window.eval("_session.Contact"), "null", "con No il contatto non viene registrato")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_slow_home(check):
    with lab_window(speedup=200) as (window, printer, server):
        prepare_plotter(window)
        printer.speedup = 1.5
        window.do("open", "CardPen", "yes")
        window.press("BtnHome")
        time.sleep(0.6)
        state = window.state()
        check.equal(state["title"], "Azzeramento degli assi…", "titolo durante l'Home")
        check(state["waiting"], "barra in movimento durante l'Home")
        check.equal(state["main"], "", "nessun pulsante principale durante l'Home")
        for button in ("BtnHome", "BtnRegisterContact", "BtnPreparePlotter", "BtnConnect", "BtnOutline"):
            check.equal(window.do("enabled", button), "False", f"{button} spento durante l'Home")
            check.contains(window.do("tooltip", button), "Attendi la fine", f"{button} spiega perché è spento")
        check("BtnEmergencyStop" in state["usable"], "l'arresto di emergenza è sempre utilizzabile")
        window.render("home_lento")
        printer.speedup = 200
        state = window.wait_until(lambda s: is_quiet(s) and s["message"], 30, "fine dell'Home")
        check.contains(state["message"], "Assi azzerati", "messaggio dell'Home")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_small_window(check):
    star = write_drawing("piccola.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        window.do("size", 1000, 640)
        time.sleep(0.3)
        check.equal(window.do("texts"), "", "nessun testo tagliato a 1000×640")
        window.render("piccola_pronto")
        window.press("BtnMain")
        time.sleep(0.2)
        window.render("piccola_domanda")
        check.equal(window.do("texts"), "", "nessun testo tagliato con la domanda")
        window.press("BtnDecline")
        window.wait_until(lambda s: "BtnMain" in s["usable"], 5, "di nuovo pronto")
        printer.speedup = 6
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 20, 40, "avviato")
        check.equal(window.do("texts"), "", "nessun testo tagliato durante il disegno")
        window.render("piccola_disegno")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and is_quiet(s), 20, "pausa")
        check.equal(window.do("texts"), "", "nessun testo tagliato in pausa")
        window.render("piccola_pausa")


def ui_preferences_saved(check):
    star = write_drawing("ricordata.svg", STAR_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    with lab_window(speedup=200, data_folder=folder) as (window, printer, server):
        window.do("nextpath", star)
        window.press("BtnOpenFile")
        window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == "ricordata.svg", 10, "file aperto")
        window.press("RdoFine")
        window.do("combo", "CmbPaper", 1)
        window.press("BtnSwapPaper")
        window.set("TxtMargin", "12,5")
        window.do("slider", "SliderSize", 65)
        window.press("BtnRotate")
        window.do("open", "CardAdvanced", "yes")
        window.set("TxtDrawSpeed", "2400")
        window.set("TxtPenLift", "4,5")
        window.do("open", "CardPen", "yes")
        window.press("RdoTouchCorner")
        window.wait_until(lambda s: s["info"] != "", 10, "disegno preparato")
        before = {name: window.do("get", name) for name in (
            "TxtPaperW", "TxtPaperH", "TxtMargin", "SliderSize", "TxtDrawSpeed", "TxtPenLift", "RdoFine", "RdoTouchCorner",
            "CmbPaper", "TxtSize", "TxtDrawingInfo", "TxtAddress")}
        window.do("size", 1111, 702)
        window.do("close")
        time.sleep(1)
        check(window.process.poll() is not None or window.lines.qsize() > 0, "la finestra si chiude")
        address = before["TxtAddress"]
    saved = json.loads((folder / "SparkXPenPlotter" / "settings.json").read_text(encoding="utf-8"))
    check.equal(saved["Options"]["QuarterTurns"], 1, "rotazione ricordata")
    check.equal(saved["Window"]["Width"], 1111, "larghezza della finestra ricordata")
    saved["Window"].update(Left=40, Top=50)
    (folder / "SparkXPenPlotter" / "settings.json").write_text(json.dumps(saved), encoding="utf-8")
    window = WindowDriver(data_folder=folder, printer="127.0.0.1:1")
    try:
        window.wait_until(lambda s: s["info"] != "", 15, "disegno ripreso")
        after = {name: window.do("get", name) for name in before}
        check.equal(after, before, "impostazioni ritrovate")
        check.equal(before["CmbPaper"].split(" ")[0], "A5", "formato A5 riconosciuto anche girato")
        check.contains(window.do("restored"), "40 50 1111 702", "posto e dimensioni della finestra ritrovati")
    finally:
        window.close()


def ui_preferences_bad(check):
    cases = {
        "corrotto": "{ questo non è json",
        "vuoto": "",
        "null": "null",
        "elenco": "[1, 2]",
        "campi nulli": '{"PrinterAddress": null, "Settings": null, "Options": null, "LastFile": null, "Window": null}',
        "foglio impossibile": '{"Settings": {"PaperWidth": 900, "PaperHeight": -4, "SafetyMargin": 0}}',
        "opzioni assurde": '{"Options": {"Threshold": 9999, "MinStroke": -3, "SizePercent": 4000, "QuarterTurns": 77}}',
        "file mancante": '{"LastFile": "C:\\\\non\\\\esiste.svg"}',
        "fuori schermo": '{"Window": {"Left": 90000, "Top": 90000, "Width": 1200, "Height": 800, "IsMaximized": false}}',
        "contatto senza stampante": '{"Contact": {"PrinterHost": "1.2.3.4", "OffsetZ": 7.5, "RegisteredAt": "2026-12-20T10:00:00"}}',
        "indirizzo sbagliato": '{"PrinterAddress": "192.168.1"}',
    }
    for name, content in cases.items():
        window = WindowDriver(preferences=content)
        try:
            state = window.wait_until(lambda s: s["info"] != "" or "Nessuna linea" in s["title"], 20, name)
            check(state["cards"]["CardDrawing"]["done"], f"{name}: il disegno di prova è pronto ({state['title']}, {state['details']})")
            expected = "esiste.svg non esiste più: è stato spostato o eliminato. È aperto il disegno di prova." if name == "file mancante" else ""
            check.equal(state["message"], expected, f"{name}: messaggio")
            check.equal(window.do("log"), "", f"{name}: nessun errore imprevisto")
            if name == "fuori schermo":
                check.contains(window.do("restored"), "CenterScreen", "posizione fuori schermo ignorata")
            if name == "indirizzo sbagliato":
                check.equal(state["title"], "Scrivi l'indirizzo della stampante", "indirizzo incompleto segnalato")
        finally:
            window.close()


def ui_second_instance(check):
    name = uuid.uuid4().hex
    first = WindowDriver(name=name)
    second = None
    try:
        first.wait_until(lambda s: s["info"] != "", 20, "prima finestra")
        second = HiddenProcess(exe, {"LAB_DATA": str(first.data), "LAB_PRINTER": "127.0.0.1:1", "LAB_NAME": name})
        code = second.wait(10)
        check(code is not None, "la seconda copia si chiude da sola")
        time.sleep(0.5)
        check.contains(first.log(), "activate", "la prima finestra viene portata avanti")
        check(first.process.poll() is None, "la prima finestra resta aperta")
    finally:
        if second is not None and second.poll() is None:
            second.kill()
        first.close()


def ui_network_at_rest(check):
    with lab_window(speedup=200) as (window, printer, server):
        get_ready(window, printer)
        contact = window.eval("_session.Contact")
        server.close()
        state = window.wait_until(lambda s: s["status"] == "Non raggiungibile", 30, "rete persa")
        check.equal(state["title"], "Stampante non raggiungibile", "titolo senza rete")
        check.equal(state["main"], "Cerca nella rete", "azione senza rete")
        window.render("senza_rete")
        server.start()
        state = window.wait_until(lambda s: s["main"] == "Disegna su carta", 30, "rete tornata")
        check.equal(window.eval("_session.Contact"), contact, "il contatto è ancora valido")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_network_during_job(check):
    star = write_drawing("rete.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        printer.speedup = 2.5
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 8, 40, "avviato")
        server.close()
        state = window.wait_until(lambda s: s["title"] == "Collegamento perso", 30, "rete persa durante il disegno")
        check.contains(state["details"], "continua il lavoro da sola", "spiega che il lavoro continua")
        check.equal(state["run"], "Running", "il lavoro non è dato per finito")
        window.render("rete_persa_disegno")
        server.start()
        state = window.wait_until(lambda s: s["title"] == "Disegno in corso", 30, "rete tornata durante il disegno")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] == "Completed", 40, "completato")
        check.contains(state["message"], "Disegno completato", "messaggio finale")


def ui_corner_and_new_paper(check):
    """The sheet does not move when the user corrects its size in the app: the corner touched stays the corner."""
    star = write_drawing("angolo.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        prepare_plotter(window)
        home(window)
        corner = (60.0, 70.0)
        touch(window, printer, place="RdoTouchCorner", tip=corner)
        window.do("open", "CardDrawing", "yes")
        window.do("combo", "CmbPaper", 2)
        window.wait_until(lambda s: s["info"] != "" and s["main"] == "Disegna su carta", 10, "foglio A6")
        question = start_drawing(window)
        check.contains(question, "148 × 105 mm", "la domanda dice le misure nuove")
        check.contains(question, "l'angolo davanti a sinistra", "la domanda dice dove va l'angolo")
        window.wait_until(lambda s: s["run"] == "Completed", 60, "completato")
        points = [point for start, end, height, is_job in printer.ink if is_job for point in (start, end)]
        lows = min(p[0] for p in points) - corner[0], min(p[1] for p in points) - corner[1]
        highs = max(p[0] for p in points) - corner[0], max(p[1] for p in points) - corner[1]
        middle = ((lows[0] + highs[0]) / 2, (lows[1] + highs[1]) / 2)
        check(abs(middle[0] - 74) < 0.06 and abs(middle[1] - 52.5) < 0.06, f"disegno al centro del foglio A6 vero: {middle}")
        check(lows[0] >= 14.9 and lows[1] >= 14.9, f"margini rispettati: {lows}")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_double_clicks(check):
    star = write_drawing("doppi.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        prepare_plotter(window)
        window.do("open", "CardPen", "yes")
        window.do("press", "BtnHome")
        window.do("press", "BtnHome")
        window.wait_until(is_quiet, 30, "Home")
        time.sleep(0.3)
        check.equal(sum(command == "G28 PEN1" for command in printer.commands), 1, "un solo Home con un doppio clic")
        touch(window, printer)
        printer.speedup = 6
        window.press("BtnMain")
        window.do("press", "BtnMain")
        window.press("BtnConfirm")
        window.do("press", "BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s), 30, "avviato")
        starts = sum(command.startswith("SDCARD_PRINT_FILE") for command in printer.commands)
        check.equal(starts, 1, "un solo avvio con clic ripetuti")
        window.press("BtnPause")
        window.do("press", "BtnPause")
        state = window.wait_until(is_quiet, 20, "pausa")
        check.equal(state["run"], "Paused", "il doppio clic su Pausa non fa riprendere subito")
        window.press("BtnCancel")
        window.do("press", "BtnCancel")
        window.do("press", "BtnConfirm")
        window.do("press", "BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 30, "interrotto")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_outline_keeps_resume(check):
    star = write_drawing("ripresa.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        printer.speedup = 6
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 35, 60, "avviato")
        window.press("BtnCancel")
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 30, "interrotto")
        before = window.do("get", "BtnResumeDrawing")
        printer.speedup = 200
        window.do("open", "CardDraw", "yes")
        window.press("BtnOutline")
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "contorno finito")
        check.equal(window.do("get", "BtnResumeDrawing"), before, "dopo il contorno si può ancora riprendere")
        check.equal(window.do("visible", "ResumePanel"), "True", "pannello di ripresa visibile")
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["question"], 5, "domanda")
        check.contains(state["questionText"], "è rimasto a metà", "avvisa che un nuovo disegno fa perdere la ripresa")
        window.press("BtnDecline")
        window.render("disegno_interrotto")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_address(check):
    with lab_window(speedup=200) as (window, printer, server):
        window.do("open", "CardPrinter", "yes")
        asked = len(printer.requests)
        window.set("TxtAddress", "192.168.1")
        window.do("leave", "TxtAddress")
        window.wait_until(  # The guide may still be on the drawing, while it is prepared
            lambda s: s["title"] == "Scrivi l'indirizzo della stampante", 15, "la guida chiede l'indirizzo")
        check.contains(window.do("get", "TxtPrinterInfo"), "Indirizzo incompleto", "indirizzo incompleto spiegato")
        window.set("TxtAddress", server_address(server))
        window.do("key", "TxtAddress", "Enter")
        window.wait_until(lambda s: s["link"] == "Ready" and s["mode"] != "", 15, "collegata di nuovo")
        window.wait_until(lambda s: s["title"] == "Prepara la stampante per la penna", 15, "torna alla guida")
        window.set("TxtAddress", "127.0.0.1:9")
        window.press("BtnConnect")
        state = window.wait_until(lambda s: s["message"] != "", 20, "nessuna risposta")
        check.contains(state["message"], "non raggiungibile", "dice che non risponde")


def server_address(server):
    return f"127.0.0.1:{server.port}"


OTHER_JOB = "\n".join(["M104 S220", "G90"] + [f"G1 X{40 + i % 50} Y{60 + i % 40} Z{20 + i * 0.01:.2f} F3000" for i in range(4000)])


def ui_job_of_others(check):
    with lab_window(speedup=4) as (window, printer, server):
        printer.pen_mounted = False
        printer.by_hand("G28")
        printer.gcodes["vaso.gcode"] = OTHER_JOB.encode()
        printer.by_hand("SDCARD_PRINT_FILE FILENAME=vaso.gcode")
        state = window.wait_until(lambda s: s["title"] == "vaso.gcode in corso", 20, "lavoro di altri")
        check.equal(state["main"], "", "nessun pulsante principale mentre stampa altro")
        check.equal(window.do("visible", "JobAdjustPanel"), "False", "niente pressione su una stampa 3D")
        for button in ("BtnHome", "BtnPreparePlotter", "BtnOutline"):
            check.equal(window.do("enabled", button), "False", f"{button} spento durante la stampa di altri")
        window.render("lavoro_di_altri")
        window.press("BtnEmergencyStop")
        state = window.wait_until(lambda s: s["question"], 5, "conferma dell'arresto")
        check.contains(state["questionText"], "vaso.gcode", "la conferma dice che cosa si ferma")
        window.do("key", "", "Escape")
        time.sleep(0.4)
        check.equal(printer.klippy, "ready", "con Esc la stampante continua")
        window.press("BtnCancel")
        state = window.wait_until(lambda s: s["question"], 5, "conferma dell'interruzione")
        check.contains(state["questionText"], "non è stato avviato da questo programma", "avvisa che il lavoro è di altri")
        window.press("BtnDecline")
        window.press("BtnEmergencyStop")
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["link"] == "KlipperStopped" and is_quiet(s), 20, "arresto")
        check.equal(printer.klippy, "shutdown", "arresto eseguito dopo la conferma")


def ui_emergency_own_job(check):
    star = write_drawing("arresto.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        printer.speedup = 6
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 50, 40, "avviato")
        check.note("durata prevista:", window.eval("_plan.Seconds"), "s, inchiostro prima dell'arresto:", len(ink_after(printer, 0)), "linee")
        window.press("BtnEmergencyStop")
        state = window.wait_until(lambda s: s["link"] == "KlipperStopped" and is_quiet(s), 20, "arresto immediato")
        check.equal(state["question"], "", "nessuna domanda per il proprio disegno")
        check.equal(state["main"], "Riavvia Klipper", "propone di riavviare Klipper")
        window.render("arresto")
        printer.speedup = 200
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["link"] == "Ready" and s["mode"] != "" and is_quiet(s), 40, "riavviato")
        check.equal(state["main"], "Azzera assi", "dopo il riavvio si azzerano gli assi")
        check.equal(state["cards"]["CardDraw"]["summary"], "Disegno interrotto", "il disegno si può ancora riprendere")
        home(window)
        touch(window, printer, place="RdoTouchAnywhere")
        window.do("open", "CardDraw", "yes")
        window.press("BtnResumeDrawing")
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "ripreso dopo l'arresto")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_dots(check):
    dots = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 60">
    <path d="M10 10 L10 10"/><path d="M50 30 L50 30"/><path d="M90 50 L90 50"/></svg>"""
    path = write_drawing("punti.svg", dots)
    one = write_drawing("punto.svg", dots.replace('<path d="M10 10 L10 10"/>', "").replace('<path d="M90 50 L90 50"/>', ""))
    with lab_window({"LastFile": str(path)}, speedup=200) as (window, printer, server):
        state = window.wait_until(lambda s: s["info"] != "", 10, "punti preparati")
        check.contains(state["info"], "3 tratti", "tre punti sono tre tratti")
        get_ready(window, printer)
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "punti disegnati")
        window.do("drop", one)
        state = window.wait_until(lambda s: "1 tratto" in s["info"], 10, "un punto solo")
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "punto disegnato")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_bad_files(check):
    good = write_drawing("buono.svg", STAR_SVG)
    cases = {
        str(lab / "data" / "disegni" / "manca.svg"): "non esiste più",
        str(write_drawing("vuoto.svg", "")): "danneggiato",
        str(write_drawing("rotto.svg", "<svg><path d='M0 0 L")): "danneggiato",
        str(write_drawing("senza.svg", '<svg xmlns="http://www.w3.org/2000/svg"><image href="a.png" width="9" height="9"/></svg>')): "non contiene linee",
        str(write_drawing("finta.png", b"non sono una immagine")): "danneggiato",
        str(write_drawing("nota.txt", "ciao")): "formato non supportato",
        str(lab / "data" / "disegni"): "",
    }
    with lab_window({"LastFile": str(good)}, speedup=200) as (window, printer, server):
        before = wait_drawn(window)
        for path, expected in cases.items():
            window.do("drop", path)
            state = window.wait_until(lambda s: s["message"] != "", 10, path)
            check.contains(state["message"], expected, f"messaggio per {Path(path).name}")
            check.equal(state["info"], before["info"], f"{Path(path).name}: il disegno di prima resta")
            check.equal(state["cards"]["CardDrawing"]["summary"], "buono.svg", f"{Path(path).name}: il file di prima resta")
            window.press("BtnCloseMessage")


def ui_save_gcode(check):
    star = write_drawing("salva.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        window.wait_until(lambda s: s["info"] != "", 10, "disegno")
        target = lab / "data" / "disegni" / "uscita.gcode"
        target.unlink(missing_ok=True)
        window.do("open", "CardDraw", "yes")
        window.press("BtnSave")
        check.contains(window.do("dialog"), "salva.gcode", "nome proposto")
        check(not target.exists(), "annullando non si salva niente")
        window.do("nextpath", target)
        window.press("BtnSave")
        state = window.wait_until(lambda s: "Salvato" in s["message"], 10, "salvato")
        check.equal(state["messageAction"], "Mostra file", "si può aprire la cartella")
        content = target.read_text(encoding="utf-8")
        check.contains(content, "G92 Z5.00", "il file salvato registra il contatto")
        check(content.index("G92 Z5.00") < content.index("G1 Z"), "prima registra, poi si alza")
        window.press("BtnMessageAction")
        check.contains(window.log(), "explorer.exe", "mostra il file")
        window.do("nextpath", "Q:\\cartella che non esiste\\x.gcode")
        window.press("BtnSave")
        state = window.wait_until(lambda s: "Impossibile" in s["message"], 10, "errore di salvataggio")
        check.contains(state["message"], "Impossibile salvare", "errore spiegato")


def ui_close_during_job(check):
    star = write_drawing("chiudi.svg", STAR_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    printer, server, address = make_printer(200)
    window = None
    try:
        window = WindowDriver(data_folder=folder, printer=address, preferences={"LastFile": str(star)})
        window.wait_until(lambda s: s["link"] == "Ready" and s["mode"] != "", 25, "collegamento")
        get_ready(window, printer)
        printer.speedup = 3
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 10, 40, "avviato")
        window.do("close")
        state = window.wait_until(lambda s: s["question"], 5, "domanda di chiusura")
        check.equal(state["question"], "Chiudere il programma?", "chiede conferma")
        window.press("BtnDecline")
        time.sleep(0.3)
        check(window.process.poll() is None, "con Annulla resta aperto")
        window.do("close")
        window.wait_until(lambda s: s["question"], 5, "domanda di chiusura")
        window.press("BtnConfirm")
        time.sleep(1)
        window.close()
        check.equal(printer.state, "printing", "la stampante continua da sola")

        window = WindowDriver(data_folder=folder, printer=address)
        state = window.wait_until(lambda s: s["title"] == "Disegno in corso", 25, "lavoro ritrovato")
        check.contains(state["details"], "· ancora ", "dice quanto manca")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "finito")
        check.contains(state["message"], "Disegno completato", "dice che è finito")
        check.equal(state["cards"]["CardDraw"]["summary"], "Completato", "la scheda anche")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
    finally:
        if window is not None:
            window.close()
        server.close()


def ui_restore_printing(check):
    with lab_window(speedup=200) as (window, printer, server):
        factory = dict(printer.config)
        prepare_plotter(window)
        check(printer.config["sensorless.cfg"] != factory["sensorless.cfg"], "configurazione plotter scritta")
        window.do("open", "CardPrinter", "yes")
        window.press("BtnRestorePrinting")
        state = window.wait_until(lambda s: s["question"], 5, "domanda di ripristino")
        check.contains(state["questionText"], "Togli prima la penna", "ricorda di togliere la penna")
        window.render("ripristino")
        window.press("BtnConfirm")
        state = window.wait_until(lambda s: s["mode"] == "Stampa 3D" and is_quiet(s), 40, "ripristinata")
        check.equal(printer.config["sensorless.cfg"], factory["sensorless.cfg"], "sensorless.cfg come di fabbrica")
        check.equal(printer.config["printer.cfg"], factory["printer.cfg"], "printer.cfg come di fabbrica")
        check.contains(state["message"], "", "messaggio")
        check.note(state["message"], "|", state["title"], "|", state["details"])


CUSTOM_SENSORLESS = """[homing_override]
axes: xyz
gcode:
  G28 X Y
  MIO_HOME_Z
"""


def ui_unknown_mode(check):
    options = {"sensorless": CUSTOM_SENSORLESS}
    with lab_window(speedup=200, printer_options=options) as (window, printer, server):
        # The guide may still be on the first card, while the drawing is prepared
        state = window.wait_until(lambda s: s["main"] != "", 20, "disegno pronto")
        check.equal(state["mode"], "Personalizzata", "configurazione sconosciuta")
        check.equal(state["main"], "Prepara plotter", "propone di preparare la stampante")
        window.do("open", "CardPrinter", "yes")
        window.render("personalizzata")
        window.press("BtnAcceptMode")
        state = window.state()
        check.equal(state["title"], "Azzera gli assi dallo schermo della stampante", "non azzera gli assi da solo")
        check.equal(window.do("enabled", "BtnHome"), "False", "Home spento con una configurazione sconosciuta")


def ui_klipper_stopped(check):
    with lab_window(speedup=200) as (window, printer, server):
        prepare_plotter(window)
        printer.shutdown("MCU 'mcu' shutdown: Timer too close")
        state = window.wait_until(lambda s: s["link"] == "KlipperStopped", 20, "Klipper fermo")
        check.equal(state["main"], "Riavvia Klipper", "propone il riavvio")
        check.contains(state["details"], "Timer too close", "dice perché si è fermato")
        window.render("klipper_fermo")
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["link"] == "Ready" and s["mode"] != "" and is_quiet(s), 40, "riavviato")
        check.contains(state["message"], "di nuovo attivo", "conferma del riavvio")
        check.equal(state["mode"], "Plotter", "la modalità resta plotter")


def ui_pressure(check):
    star = write_drawing("pressione.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        printer.speedup = 4
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 10, 40, "avviato")
        for _ in range(3):
            window.press("BtnJobHeavier")
            window.wait_until(lambda s: s["activity"] == "null", 20, "regolazione")
        window.wait_until(lambda s: (s["progress"] or 0) > 60, 60, "avanti")
        check.equal(window.do("get", "TxtAdjustment"), "0,15 mm più in basso", "correzione mostrata")
        lowest = [height for _, _, height, is_job in printer.ink[-20:] if is_job]
        check(all(abs(height + 0.15) < 0.02 for height in lowest[-3:]), f"la penna preme di più: {lowest[-3:]}")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and is_quiet(s), 20, "pausa")
        window.press("BtnJobLighter")
        window.wait_until(lambda s: s["activity"] == "null", 20, "regolazione in pausa")
        printer.speedup = 30
        before = len(printer.ink)
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        heights = {round(height, 2) for _, _, height, is_job in printer.ink[before:] if is_job}
        check(all(abs(height + 0.10) < 0.02 for height in heights), f"la correzione fatta in pausa resta: {heights}")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_contact_lost(check):
    with lab_window(speedup=200) as (window, printer, server):
        get_ready(window, printer)
        printer.restart()
        state = window.wait_until(lambda s: s["main"] == "Azzera assi", 40, "stampante riavviata")
        check.contains(state["message"], "non ricorda più l'altezza", "avvisa che il contatto è perso")
        home(window)
        touch(window, printer)
        printer.by_hand("G91\nG1 X20 F6000\nG90")
        time.sleep(17)
        printer.by_hand("G91\nG1 X20 F6000\nG90")
        state = window.wait_until(lambda s: s["title"] == "Controlla il contatto con il foglio", 20, "mossa da altri")
        check.contains(state["details"], "è stata mossa", "spiega il dubbio")
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["question"], 5, "domanda")
        check.contains(state["questionText"], "è stata mossa", "il dubbio è nella domanda")
        window.press("BtnDecline")


def ui_questions(check):
    with lab_window(speedup=200) as (window, printer, server):
        window.wait_until(lambda s: "BtnMain" in s["usable"] and is_quiet(s), 20, "disegno di prova pronto")
        check.note("attivazione", window.do("activate"))
        window.press("BtnMain")
        window.wait_until(lambda s: s["question"], 5, "domanda")
        check.equal(window.do("focus"), "Button BtnConfirm", "Invio conferma le domande innocue")
        window.do("key", "", "Escape")
        check.equal(window.state()["question"], "", "Esc chiude la domanda")
        prepare_plotter(window)
        window.do("open", "CardPrinter", "yes")
        window.press("BtnRestorePrinting")
        window.wait_until(lambda s: s["question"], 5, "domanda pericolosa")
        check.equal(window.do("focus"), "Button BtnDecline", "Invio non conferma le domande pericolose")
        check.contains(window.do("press", "BtnHome"), "BLOCKED", "dietro la domanda non si può premere niente")
        check.equal(window.do("drop", str(samples / "calibrazione.svg")), "refused", "durante una domanda non si trascinano file")
        window.press("BtnDecline")


def ui_unexpected_error(check):
    with lab_window(speedup=200) as (window, printer, server):
        window.do("throw")
        time.sleep(0.5)
        log = window.log()
        check.contains(log, "box", "un errore imprevisto viene mostrato")
        check(window.process.poll() is None, "il programma resta aperto")
        check.note(log)


def make_big_svg(strokes=9000):
    import random
    generator = random.Random(7)
    lines = []
    for _ in range(strokes):
        x = generator.uniform(0, 800)
        y = generator.uniform(0, 600)
        points = " ".join(f"{x + generator.uniform(-12, 12):.2f},{y + generator.uniform(-12, 12):.2f}" for _ in range(6))
        lines.append(f'<polyline points="{points}"/>')
    return '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 800 600">' + "".join(lines) + "</svg>"


def open_and_wait(window, path, timeout=90):
    before = window.state()["info"]
    window.do("drop", path)
    return window.wait_until(
        lambda s: s["cards"]["CardDrawing"]["summary"] == path.name and "tratti" in s["info"] and s["info"] != before,
        timeout, path.name)


def ui_big_files(check):
    big = write_drawing("grande.svg", make_big_svg())
    picture = write_drawing("foto.png", make_photo())
    photo = picture.with_suffix(".jpg")
    with lab_window(speedup=200) as (window, printer, server):
        window.expect_ok("jpeg", picture, photo)
        window.wait_until(lambda s: "tratti" in s["info"], 15, "disegno di prova")
        for path in (big, photo):
            window.do("hang")
            begin = time.time()
            state = open_and_wait(window, path)
            seconds = time.time() - begin
            time.sleep(0.5)
            hang = float(window.do("hang"))
            check.note(f"{path.name}: pronto in {seconds:.1f} s, blocco massimo {hang:.0f} ms, {state['info']}")
            check(hang < 400, f"{path.name}: la finestra non resta bloccata ({hang:.0f} ms)")
            window.render("grande_" + path.stem)
            begin = time.time()
            window.do("hang")
            for value in (90, 80, 70, 60, 50):
                window.do("slider", "SliderSize", value)
            window.wait_until(lambda s: "tratti" in s["info"] and s["info"] != state["info"], 60, "dimensione cambiata")
            time.sleep(0.5)
            seconds = time.time() - begin
            hang = float(window.do("hang"))
            check.note(f"{path.name}: ridimensionato in {seconds:.1f} s, blocco massimo {hang:.0f} ms, {window.state()['info']}")
            check(hang < 400, f"{path.name}: la finestra non si blocca muovendo il cursore ({hang:.0f} ms)")
            window.do("slider", "SliderSize", 100)
            window.wait_until(lambda s: s["info"] == state["info"], 60, "dimensione di prima")
        open_and_wait(window, big)
        get_ready(window, printer)
        printer.speedup = 40
        window.do("hang")
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s), 60, "avviato")
        window.wait_until(lambda s: (s["progress"] or 0) > 3, 120, "avanza")
        hang = float(window.do("hang"))
        check.note(f"disegno di un file grande: blocco massimo {hang:.0f} ms")
        check(hang < 400, f"la finestra non si blocca durante un disegno grande ({hang:.0f} ms)")
        window.render("grande_in_corso")


def ui_file_during_job(check):
    first = write_drawing("primo.svg", STAR_SVG)
    second = write_drawing("secondo.svg", STAR_SVG.replace('r="15"', 'r="8"'))
    with lab_window({"LastFile": str(first)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        printer.speedup = 5
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 20, 40, "avviato")
        window.do("drop", second)
        state = window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == "secondo.svg", 10, "secondo file")
        time.sleep(0.5)
        state = window.state()
        check.equal(state["title"], "Disegno in corso", "il disegno continua")
        check.note("in basso a destra:", state["info"])
        window.render("file_durante")
        printer.speedup = 200
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        state = window.state()
        check.equal(state["cards"]["CardDraw"]["done"], False, "il secondo file non risulta già disegnato")
        check.contains(state["info"], "5 tratti", "torna a mostrare il disegno aperto")
        check.equal(state["main"], "Disegna su carta", "si può disegnare il secondo")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_outdated_mode(check):
    """The protection written by the version of before, which did not refuse the 3D prints."""
    with lab_window(speedup=200) as (window, printer, server):
        prepare_plotter(window)
        current = printer.config["sensorless.cfg"].decode("utf-8")
        main_config = printer.config["printer.cfg"].decode("utf-8")
    old = re.sub(r" +\{% if 'PEN' not in params %\}.*?\{% endif %\}\n", "", current, count=1, flags=re.S)
    check("SET_HOMED=Z" in old and "action_raise_error" not in old and "action_raise_error" in current, "la protezione di prima")
    options = {"sensorless": old, "printer_cfg": main_config}
    with lab_window(speedup=200, printer_options=options) as (window, printer, server):
        window.wait_until(lambda s: s["mode"] == "Plotter · da aggiornare", 20, "modalità da aggiornare")
        state = wait_ready_bar(window, "Aggiorna")
        check.equal(state["title"], "Aggiorna la protezione della penna", "titolo")
        check.equal(state["main"], "Aggiorna", "pulsante principale")
        window.render("modalita_da_aggiornare")
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["question"], 5, "domanda")
        check.note(state["question"], "|", state["questionText"])
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["mode"] == "Plotter" and is_quiet(s), 60, "aggiornata")
        check.equal(printer.config["sensorless.cfg"].decode("utf-8"), current, "la configurazione è aggiornata")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def number_of(window, path):
    return float(window.eval(path).replace(",", "."))


def wait_drawn(window, timeout=30):
    """Waits for the drawing asked by the last change, or for the file being read."""
    time.sleep(0.05)
    flags = ("_isLoading", "_isPreparing", "_isPlanStale")
    window.wait_until(lambda s: all(window.eval(flag) == "False" for flag in flags), timeout, "disegno pronto")
    return window.state()


def write_text(window, content):
    window.set("TxtText", content)
    return wait_drawn(window)


def ink_of_job(printer):
    return [point for start, end, height, is_job in printer.ink if is_job for point in (start, end)]


def ui_text(check):
    star = write_drawing("prima_del_testo.svg", STAR_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    long_text = ("Caro nonno, ti scrivo questa lettera con la stampante che muove una penna vera: "
                 "le parole vanno a capo da sole e riempiono il foglio.")
    with lab_window({"LastFile": str(star)}, speedup=200, data_folder=folder) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "TextPanel"), "False", "con un file il pannello del testo è nascosto")
        window.press("BtnRotate")
        wait_drawn(window)
        window.press("BtnWriteText")
        state = wait_drawn(window)
        check.equal(window.do("visible", "TextPanel"), "True", "pannello del testo visibile")
        check.equal(window.do("focus"), "TextBox TxtText", "si può scrivere subito")
        check.equal(state["title"], "Manca il testo da disegnare", "la guida chiede il testo")
        check.equal(state["main"], "", "senza testo non c'è un pulsante principale")
        check.equal(window.eval("_options.QuarterTurns"), "0", "la rotazione del file non vale per il testo")
        window.render("testo_vuoto")

        state = write_text(window, "Ciao mondo")
        check(abs(number_of(window, "Drawing.Width") - 170) < 0.1, f"il testo riempie i margini: {window.eval('Drawing.Width')}")
        check.equal(state["cards"]["CardDrawing"]["summary"], "Testo «Ciao mondo»", "scheda del disegno")
        window.do("slider", "SliderSize", 50)
        full = number_of(window, "Drawing.Scale")
        wait_drawn(window)
        check(abs(number_of(window, "Drawing.Scale") * 2 - full) < 0.01, "metà dimensione = lettere alte la metà")
        window.do("slider", "SliderSize", 100)

        write_text(window, long_text)
        advice = window.do("get", "TxtTextHint")
        check.contains(advice, "A capo automatico", "consiglia di andare a capo")
        small = number_of(window, "Drawing.Scale")
        window.press("ChkWrap")
        wait_drawn(window)
        large = number_of(window, "Drawing.Scale")
        width, height = number_of(window, "Drawing.Width"), number_of(window, "Drawing.Height")
        check(large > small * 3, f"andando a capo le lettere sono molto più grandi: {small} -> {large}")
        check(width <= 170.01 and height <= 120.01, f"il testo sta nei margini: {width} × {height}")
        check(height > 90, f"il testo riempie il foglio: {height}")
        check.note(window.do("get", "TxtTextHint"))
        window.render("testo_a_capo")
        window.press("BtnRotate")
        wait_drawn(window)
        width, height = number_of(window, "Drawing.Width"), number_of(window, "Drawing.Height")
        check(width <= 170.01 and height <= 120.01, f"girato sta nei margini: {width} × {height}")
        check(width > 130, f"girato riempie il foglio: {width}")
        window.render("testo_girato")
        for _ in range(3):
            window.press("BtnRotate")
        wait_drawn(window)

        write_text(window, "ciao 漢字 你好")
        check.contains(window.do("get", "TxtDrawingWarning"), "漢", "avvisa dei caratteri che la penna non sa fare")
        check.equal(window.do("visible", "TxtDrawingWarning"), "True", "avviso visibile")
        window.render("testo_caratteri_mancanti")
        count = int(window.eval("CmbFont.Items.Count"))
        check(count > 20, f"i caratteri di Windows sono in elenco: {count}")
        milliseconds = float(window.do("dropdown", "CmbFont"))
        check(milliseconds < 400, f"l'elenco dei caratteri si apre subito: {milliseconds} ms")
        check.equal(window.do("combo", "CmbFont", "Arial"), "ok", "carattere scelto")
        state = wait_drawn(window)
        check.equal(window.do("visible", "TxtDrawingWarning"), "False", "con un carattere di Windows l'avviso sparisce")
        window.render("testo_arial")
        write_text(window, "Buon compleanno!\nda tutti noi")
        window.do("combo", "CmbFont", "Segoe Script")
        wait_drawn(window)
        window.press("RdoAlignRight")
        wait_drawn(window)
        window.render("testo_corsivo")
        check.equal(window.eval("_text.Align"), "Right", "allineamento a destra")

        target = lab / "data" / "disegni" / "Testo.gcode"
        target.unlink(missing_ok=True)
        window.do("open", "CardDraw", "yes")
        window.press("BtnSave")
        check.contains(window.do("dialog"), "Testo.gcode", "nome proposto")

        window.do("hang")
        write_text(window, "Lorem ipsum dolor sit amet consectetur. " * 125)
        time.sleep(0.5)
        hang = float(window.do("hang"))
        check.note(f"5000 caratteri con Segoe Script: blocco massimo {hang:.0f} ms, {window.state()['info']}")
        check(hang < 400, f"la finestra non si blocca con un testo lungo ({hang:.0f} ms)")
        window.render("testo_lunghissimo")

        window.do("drop", star)
        window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == star.name, 15, "file aperto")
        wait_drawn(window)
        check.equal(window.do("visible", "TextPanel"), "False", "un file nasconde il pannello del testo")
        window.press("BtnWriteText")
        wait_drawn(window)
        check.contains(window.do("get", "TxtText"), "Lorem ipsum", "«Scrivi testo» ritrova il testo")
        write_text(window, "Buon compleanno!\nda tutti noi")
        window.do("leave", "TxtText")
        window.do("combo", "CmbFont", 0)
        state = wait_drawn(window)
        get_ready(window, printer)
        question = start_drawing(window)
        check.contains(question, "Testo «Buon compleanno! da tutt…»", "la domanda dice che si disegna il testo")
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "testo disegnato")
        points = ink_of_job(printer)
        center = window.eval("_session.Contact")
        width = max(point[0] for point in points) - min(point[0] for point in points)
        height = max(point[1] for point in points) - min(point[1] for point in points)
        check(width <= 170.1 and height <= 120.1, f"inchiostro nei margini: {width:.1f} × {height:.1f}")
        check(abs(width - 170) < 0.2 or abs(height - 120) < 0.2, f"inchiostro grande quanto il foglio: {width:.1f} × {height:.1f}")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        window.do("combo", "CmbFont", "Segoe Script")
        wait_drawn(window)
        before = {name: window.do("get", name) for name in ("TxtText", "CmbFont", "ChkWrap", "RdoAlignRight", "TxtDrawingInfo")}
        window.do("close")
        time.sleep(1)
    window = WindowDriver(data_folder=folder, printer="127.0.0.1:1")
    try:
        wait_drawn(window)
        time.sleep(1.5)
        wait_drawn(window)
        after = {name: window.do("get", name) for name in before}
        check.equal(after, before, "testo e scelte ritrovati riaprendo")
        check.equal(window.do("visible", "TextPanel"), "True", "riaprendo si torna al testo")
        check.equal(window.do("log"), "", "nessun errore imprevisto")
    finally:
        window.close()


def ui_shading(check):
    photo = write_drawing("aereo.png", make_photo(1200, 900, 40))
    blank = write_drawing("bianca.png", make_gray_picture(255))
    soft = write_drawing("sfumata.png", make_gray_picture(255, spot=60))
    star = write_drawing("prima_della_foto.svg", STAR_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    with lab_window({"LastFile": str(star)}, speedup=200, data_folder=folder) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "ImagePanel"), "False", "con un SVG non si sceglie lo stile")
        state = open_and_wait(window, photo)
        wait_drawn(window)
        check.equal(window.do("visible", "ImagePanel"), "True", "con una foto si sceglie lo stile")
        check.equal(window.do("get", "RdoEdges"), "True", "si parte dai bordi")
        check.equal(window.do("visible", "MinStrokePanel"), "True", "i tratti corti si scartano solo dai bordi")
        window.do("hang")
        infos = {"Bordi": state["info"]}
        for button, style, name in (("RdoHatching", "Hatching", "Tratteggio"), ("RdoWaves", "Waves", "Onde")):
            window.press(button)
            state = wait_drawn(window)
            infos[name] = state["info"]
            check.equal(window.eval("_options.Style"), style, f"stile {name}")
            check.equal(window.do("visible", "MinStrokePanel"), "False", f"{name}: niente scelta dei tratti corti")
            width, height = number_of(window, "Drawing.Width"), number_of(window, "Drawing.Height")
            check(width <= 170.01 and height <= 120.01, f"{name}: sta nei margini: {width} × {height}")
            check(width > 165 or height > 115, f"{name}: riempie il foglio: {width} × {height}")
            window.render("stile_" + name.lower())
        check.equal(len(set(infos.values())), 3, f"ogni stile dà un disegno diverso: {infos}")
        for name, info in infos.items():
            check.note(f"{name}: {info}")
        for value in (100, 80, 60, 40):
            window.do("slider", "SliderDetail", value)
        window.press("BtnRotate")
        wait_drawn(window)
        time.sleep(0.3)
        hang = float(window.do("hang"))
        check(hang < 400, f"la finestra non si blocca cambiando stile e dettaglio ({hang:.0f} ms)")
        width, height = number_of(window, "Drawing.Width"), number_of(window, "Drawing.Height")
        check(width <= 170.01 and height <= 120.01, f"girata sta nei margini: {width} × {height}")

        state = open_soon(window, blank)
        check.contains(window.do("tooltip", "BtnSave") + state["details"], "bianca", "con un'immagine bianca lo dice")
        check.equal(state["info"], "", "con un'immagine bianca non c'è disegno")
        window.render("stile_bianca")
        open_soon(window, soft)
        check("tratti" in window.state()["info"], "una sfumatura si disegna con le onde")
        window.press("RdoEdges")
        state = wait_drawn(window)
        if state["info"] == "":
            window.do("open", "CardDraw", "yes")
            check.contains(window.do("tooltip", "BtnSave") + state["details"], "Tratteggio", "senza bordi propone il tratteggio")
        else:
            check.note("la sfumatura ha dei bordi:", state["info"])

        window.press("RdoHatching")
        window.press("RdoMarker")
        window.do("slider", "SliderDetail", 0)
        window.do("slider", "SliderSize", 60)
        state = wait_drawn(window)
        check.note("sulla stampante simulata:", state["info"])
        get_ready(window, printer)
        question = start_drawing(window)
        check.contains(question, soft.name, "la domanda dice quale foto si disegna")
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 240, "foto disegnata")
        points = ink_of_job(printer)
        width = max(point[0] for point in points) - min(point[0] for point in points)
        height = max(point[1] for point in points) - min(point[1] for point in points)
        check(width <= 102.1 and height <= 72.1, f"inchiostro nei margini al 60%: {width:.1f} × {height:.1f}")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        before = {name: window.do("get", name) for name in ("RdoHatching", "RdoMarker", "SliderDetail", "SliderSize", "TxtDrawingInfo")}
        window.do("close")
        time.sleep(1)
    window = WindowDriver(data_folder=folder, printer="127.0.0.1:1")
    try:
        window.wait_until(lambda s: "tratti" in s["info"], 30, "foto ripresa")
        wait_drawn(window)
        after = {name: window.do("get", name) for name in before}
        check.equal(after, before, "stile e foto ritrovati riaprendo")
        check.equal(window.do("log"), "", "nessun errore imprevisto")
    finally:
        window.close()


def open_soon(window, path):
    """Opens a file that may have nothing to draw."""
    window.do("drop", path)
    window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == path.name, 60, path.name)
    return wait_drawn(window)


def ui_file_changes(check):
    path = write_drawing("cambia.svg", STAR_SVG)
    changed = STAR_SVG.replace("</svg>", '<path d="M20 20 L150 100"/></svg>')
    again = STAR_SVG.replace("</svg>", '<path d="M20 20 L150 100 M20 100 L150 20"/></svg>')

    def strokes():
        return int(window.eval("Drawing.Strokes.Count"))

    def wait_strokes(count, what, timeout=8):
        begin = time.time()
        while strokes() != count and time.time() - begin < timeout:
            time.sleep(0.1)
        check.equal(strokes(), count, what)
        return time.time() - begin

    with lab_window({"LastFile": str(path)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        first = strokes()
        window.press("BtnRotate")
        window.do("slider", "SliderSize", 70)
        wait_drawn(window)
        time.sleep(2.5)
        check.equal(window.state()["message"], "", "senza modifiche nessun messaggio")
        path.write_text(changed, encoding="utf-8")
        seconds = wait_strokes(first + 1, "il disegno segue il file salvato")
        check.note(f"aggiornato dopo {seconds:.1f} s")
        wait_drawn(window)
        state = window.state()
        check.contains(state["message"], "cambia.svg è cambiato", "lo dice")
        check.equal(window.eval("_options.QuarterTurns"), "1", "la rotazione resta")
        check.equal(window.eval("_options.SizePercent"), "70", "la dimensione resta")
        window.render("file_cambiato")

        path.write_text(changed[:len(changed) // 2], encoding="utf-8")
        state = window.wait_until(lambda s: "resta il disegno di prima" in s["message"], 8, "file rovinato")
        check.note(state["message"])
        check.equal(strokes(), first + 1, "con un file rovinato resta il disegno di prima")
        window.press("BtnCloseMessage")
        time.sleep(2.5)
        check.equal(window.state()["message"], "", "il problema viene detto una volta sola")
        path.write_text(again, encoding="utf-8")
        wait_strokes(first + 2, "quando il file torna buono si aggiorna")

        path.unlink()
        time.sleep(2.5)
        check.equal(strokes(), first + 2, "se il file sparisce resta il disegno")
        replacement = path.with_suffix(".tmp")
        replacement.write_text(changed, encoding="utf-8")
        replacement.replace(path)
        wait_strokes(first + 1, "salvataggio con sostituzione del file")

        import ctypes
        import msvcrt
        import os
        from ctypes import wintypes
        create_file = ctypes.windll.kernel32.CreateFileW
        create_file.restype = wintypes.HANDLE
        create_file.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
        handle = create_file(str(path), 0x40000000, 0, None, 2, 0x80, None)
        with os.fdopen(msvcrt.open_osfhandle(handle, os.O_WRONLY), "w", encoding="utf-8") as locked:
            locked.write(again)
            locked.flush()
            time.sleep(3)
            check.equal(strokes(), first + 1, "mentre l'altro programma lo tiene occupato non cambia niente")
            check.equal(window.state()["message"].startswith("Il file è cambiato, ma"), False, "e non si lamenta")
        wait_strokes(first + 2, "appena è libero si aggiorna")

        get_ready(window, printer)
        printer.speedup = 8
        window.press("BtnMain")
        window.wait_until(lambda s: s["question"], 10, "domanda")
        path.write_text(changed, encoding="utf-8")
        time.sleep(2.5)
        check.equal(strokes(), first + 2, "con la domanda aperta il disegno non cambia")
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s), 20, "avviato")
        time.sleep(1.5)
        state = window.state()
        check.equal(strokes(), first + 2, "durante il disegno non cambia")
        check.equal(state["title"], "Disegno in corso", "il disegno continua")
        printer.speedup = 200
        window.wait_until(lambda s: s["run"] == "Completed", 60, "completato")
        wait_strokes(first + 1, "dopo il disegno si aggiorna")
        state = window.state()
        check.contains(state["message"], "Disegno completato", "il messaggio importante non viene coperto")
        check.equal(state["cards"]["CardDraw"]["done"], False, "la versione nuova non risulta già disegnata")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_real_size(check):
    label = write_drawing("etichetta.svg", """<svg xmlns="http://www.w3.org/2000/svg" width="80mm" height="40mm" viewBox="0 0 80 40">
<rect x="1" y="1" width="78" height="38" fill="none" stroke="black"/><path d="M10 20 L70 20" stroke="black"/></svg>""")
    page = write_drawing("pagina.svg", """<svg xmlns="http://www.w3.org/2000/svg" width="210mm" height="297mm" viewBox="0 0 210 297">
<rect x="10" y="10" width="190" height="277" fill="none" stroke="black"/></svg>""")
    folder = lab / "data" / uuid.uuid4().hex[:10]
    with lab_window({"LastFile": str(label)}, speedup=200, data_folder=folder) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "ChkRealSize"), "True", "con un SVG si può chiedere la misura reale")
        check(number_of(window, "Drawing.Width") > 160, "di solito riempie il foglio")
        window.press("ChkRealSize")
        state = wait_drawn(window)
        check(abs(number_of(window, "Drawing.Width") - 78) < 0.02, f"larghezza reale: {window.eval('Drawing.Width')}")
        check(abs(number_of(window, "Drawing.Height") - 38) < 0.02, f"altezza reale: {window.eval('Drawing.Height')}")
        check.contains(state["info"], "78 × 38 mm", "la misura è scritta sotto l'anteprima")
        window.render("misure_reali")
        window.do("slider", "SliderSize", 50)
        wait_drawn(window)
        check(abs(number_of(window, "Drawing.Width") - 39) < 0.02, "50% = scala 1:2")
        window.do("slider", "SliderSize", 100)
        wait_drawn(window)
        window.do("close")
        time.sleep(1)
    window = WindowDriver(data_folder=folder, printer="127.0.0.1:1")
    try:
        window.wait_until(lambda s: s["info"] != "", 15, "disegno ripreso")
        check.equal(window.do("get", "ChkRealSize"), "True", "riaprendo la scelta resta")
        check(abs(number_of(window, "Drawing.Width") - 78) < 0.02, "riaprendo la misura resta")
    finally:
        window.close()
    with lab_window({"LastFile": str(label)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        window.press("ChkRealSize")
        wait_drawn(window)
        get_ready(window, printer)
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "disegnato")
        points = ink_of_job(printer)
        width = max(point[0] for point in points) - min(point[0] for point in points)
        height = max(point[1] for point in points) - min(point[1] for point in points)
        check(abs(width - 78) < 0.05 and abs(height - 38) < 0.05, f"sul foglio misura {width:.2f} × {height:.2f} mm")

        open_soon(window, page)
        check.equal(window.do("get", "ChkRealSize"), "False", "un altro file riparte riempiendo il foglio")
        window.press("ChkRealSize")
        state = wait_drawn(window)
        check.equal(state["title"], "Il disegno non sta sul foglio", "titolo quando non ci sta")
        check.contains(state["details"], "190 × 277", "dice quanto è grande")
        check.equal(state["main"], "", "non si può disegnare")
        check.note(state["details"])
        window.do("open", "CardDraw", "yes")
        for button in ("BtnOutline", "BtnDryRun", "BtnSave"):
            check.equal(window.do("enabled", button), "False", f"{button} spento")
        window.render("misure_reali_troppo_grande")
        window.do("slider", "SliderSize", 40)
        state = wait_drawn(window)
        check.equal(state["title"], "Tutto pronto", "ridotto ci sta")
        window.press("BtnWriteText")
        write_text(window, "ciao")
        check.equal(window.do("visible", "ChkRealSize"), "False", "un testo non ha una misura reale")
        check(number_of(window, "Drawing.Width") < 171, "il testo sta nei margini")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def drawn_strokes(window):
    return int(window.eval("Preview._drawn.Stroke"))


def drawn_so_far(window):
    """The stroke in progress and how many points of it are drawn: the first one may be long."""
    return drawn_strokes(window), int(window.eval("Preview._drawn.Point"))


def ui_simulation(check):
    star = write_drawing("stella_simulata.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        total = number_of(window, "_plan.Seconds")
        strokes = int(window.eval("Drawing.Strokes.Count"))
        check.equal(window.do("visible", "SimulationPanel"), "True", "col disegno c'è la simulazione")
        check.contains(window.do("get", "TxtSimulation"), "0:00 / ", "durata scritta")
        check.note(window.do("get", "TxtSimulation"), "stimati", total, "s, tratti", strokes)
        commands = len(printer.commands)
        gcodes = len(printer.gcodes)

        window.press("BtnSimulate")
        check.equal(window.do("get", "BtnSimulate"), "Pausa", "mentre va si può fermare")
        window.wait_until(lambda s: number_of(window, "_simulatedSeconds") > total * 0.3, 20, "la simulazione avanza")
        window.press("BtnSimulate")
        check.equal(window.do("get", "BtnSimulate"), "Simula", "in pausa si può farla continuare")
        stopped = number_of(window, "_simulatedSeconds")
        drawn = drawn_so_far(window)
        check((0, 0) < drawn < (strokes, 0), f"disegnato in parte: {drawn} di {strokes}")
        window.render("simulazione")
        time.sleep(0.5)
        check.equal(number_of(window, "_simulatedSeconds"), stopped, "in pausa resta ferma")
        window.press("BtnSimulate")
        window.wait_until(lambda s: number_of(window, "_simulatedSeconds") > stopped, 5, "riprende da dove era")
        window.wait_until(lambda s: window.eval("_simulatedSeconds") == "null", 40, "alla fine si spegne da sola")
        check.equal(drawn_so_far(window), (0, 0), "alla fine torna il disegno da fare")
        check.contains(window.do("get", "TxtSimulation"), "0:00 / ", "alla fine il cursore torna all'inizio")
        check.equal(window.do("get", "BtnSimulate"), "Simula", "alla fine si può ripetere")

        # The user chooses the moment
        window.do("slider", "SliderSimulation", total / 2)
        middle = drawn_so_far(window)
        check((0, 0) < middle < (strokes, 0), f"a metà del tempo: {middle} tratti di {strokes}")
        window.do("slider", "SliderSimulation", total)
        check.equal(drawn_strokes(window), strokes, "alla fine del cursore è tutto disegnato")
        window.do("slider", "SliderSimulation", total / 2)
        check.equal(drawn_so_far(window), middle, "tornando indietro si vede di meno")
        window.do("slider", "SliderSimulation", 0)
        check.equal(window.eval("_simulatedSeconds"), "null", "a zero è spenta")
        check.equal(drawn_so_far(window), (0, 0), "a zero non c'è inchiostro")

        # What switches it off
        window.press("BtnSimulate")
        window.do("key", "", "Escape")
        check.equal(window.eval("_simulatedSeconds"), "null", "Esc la ferma")
        window.press("BtnSimulate")
        window.do("slider", "SliderSize", 50)
        wait_drawn(window)
        check.equal(window.eval("_simulatedSeconds"), "null", "cambiando il disegno si ferma")
        check.equal(window.eval("_simulationTimer.IsEnabled"), "False", "anche il temporizzatore si ferma")
        window.press("BtnSimulate")
        window.press("BtnWriteText")
        write_text(window, "ciao")
        check.equal(window.eval("_simulatedSeconds"), "null", "cambiando file si ferma")
        window.press("BtnSimulate")
        write_text(window, "")
        time.sleep(0.4)
        check.equal(window.do("visible", "SimulationPanel"), "False", "senza disegno non c'è")
        check.equal(window.eval("_simulatedSeconds"), "null", "senza disegno si ferma")
        write_text(window, "ciao")
        check.equal(window.do("visible", "SimulationPanel"), "True", "col testo torna")

        after = [command for command in printer.commands[commands:]]
        check.equal((after, len(printer.gcodes)), ([], gcodes), "la simulazione non manda niente alla stampante")

        # The real pen comes first
        get_ready(window, printer)
        window.press("BtnSimulate")
        time.sleep(0.2)
        check(window.eval("_simulatedSeconds") != "null", "avviata con la stampante pronta")
        window.do("open", "CardPen", "yes")
        window.press("Alza la penna di 1 mm")
        window.wait_until(is_quiet, 10, "passo finito")
        check.equal(window.eval("_simulatedSeconds"), "null", "muovendo la penna si ferma")

        printer.speedup = 4
        window.press("BtnSimulate")
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 10, 40, "disegno avviato")
        check.equal(window.do("visible", "SimulationPanel"), "False", "durante il disegno non c'è")
        check.equal(window.eval("_simulatedSeconds"), "null", "avviando il disegno si ferma")
        printer.speedup = 200
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        all_strokes = int(window.eval("Drawing.Strokes.Count"))
        check.equal(window.do("visible", "SimulationPanel"), "True", "finito il disegno torna")
        check.equal(drawn_strokes(window), all_strokes, "l'inchiostro vero si vede")
        window.do("slider", "SliderSimulation", number_of(window, "_plan.Seconds") / 2)
        check(drawn_strokes(window) < all_strokes, "si può simulare anche dopo")
        window.do("key", "", "Escape")
        check.equal(drawn_strokes(window), all_strokes, "poi torna l'inchiostro vero")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_simulation_big(check):
    big = write_drawing("grande_simulato.svg", make_big_svg())
    with lab_window({"LastFile": str(big)}, speedup=200) as (window, printer, server):
        window.wait_until(lambda s: s["info"] != "" and not s["waiting"], 60, "disegno grande")
        wait_drawn(window, 60)
        total = number_of(window, "_plan.Seconds")
        window.do("hang")
        window.press("BtnSimulate")
        time.sleep(4)
        window.press("BtnSimulate")
        check.note("blocco massimo mentre va:", window.do("hang"), "ms")
        slowest = 0
        for step in range(40):
            place = total * (0.5 + 0.45 * math.sin(step * 0.7))
            begin = time.perf_counter()
            window.do("slider", "SliderSimulation", place)
            slowest = max(slowest, time.perf_counter() - begin)
        time.sleep(0.3)
        hang = float(window.do("hang"))
        check.note(f"blocco massimo trascinando avanti e indietro: {hang} ms, passo più lento {slowest * 1000:.0f} ms")
        check(hang < 250, f"la finestra risponde anche trascinando: {hang} ms")
        window.do("size", 1000, 640)
        time.sleep(0.4)
        window.render("simulazione_piccola")


COLORS_SVG = """<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 200 150' fill='none'>
<path stroke='blue' d='M30 30 L170 120 M35 50 L95 125 M60 25 L160 25'/>
<path stroke='#ffd400' d='M10 10 H190 V140 H10 Z'/>
<path stroke='red' d='M30 120 L170 30 M100 20 V130'/>
</svg>"""


def wait_ready_bar(window, main, timeout=30, what=None):
    """Waits until the main button shows the given text and can be pressed."""
    return window.wait_until(
        lambda s: is_quiet(s) and s["main"] == main and s["mainEnabled"], timeout, what or f"pulsante «{main}»")


def wait_question(window, timeout=20):
    return window.wait_until(lambda s: s["question"] != "", timeout, "domanda")


def swap_pen(printer, longer=0.0, aside=(0.0, 0.0)):
    """The user takes a pen off and puts another one, that sticks out more or is a bit aside."""
    with printer.lock:
        printer.real[2] -= longer
        printer.pen_offset = (printer.pen_offset[0] + aside[0], printer.pen_offset[1] + aside[1])


def ink_after(printer, start):
    """The lines drawn by the jobs. A long one is sent in pieces, here joined again."""
    lines = []
    for begin, end, height, is_job in printer.ink[start:]:
        if not is_job:
            continue
        if lines and goes_on(lines[-1], begin, end):
            lines[-1] = (lines[-1][0], end)
        else:
            lines.append((begin, end))
    return lines


def goes_on(line, begin, end):
    """The pen goes on from where it was, in the same direction."""
    ahead = (line[1][0] - line[0][0], line[1][1] - line[0][1])
    step = (end[0] - begin[0], end[1] - begin[1])
    if math.dist(line[1], begin) > 0.001 or ahead[0] * step[0] + ahead[1] * step[1] <= 0:
        return False
    return distance_to_ink([(line[0], end)], [begin])[0] < 0.02


def expected_point(window, x, y):
    """Where a point of COLORS_SVG has to be on the bed. Its rectangle is the outline of the whole drawing."""
    left = number_of(window, "Drawing.MinX")
    top = number_of(window, "Drawing.MaxY")
    scale = number_of(window, "Drawing.Scale")
    return left + (x - 10) * scale, top - (y - 10) * scale


def check_segments(check, segments, expected, what, tolerance=0.06):
    """The ink is made of the expected lines, in any order and direction."""
    missing = []
    for begin, end in expected:
        def is_same(line):
            return any(
                math.dist(line[0], first) < tolerance and math.dist(line[1], last) < tolerance
                for first, last in ((begin, end), (end, begin)))
        if not any(is_same(line) for line in segments):
            missing.append((begin, end))
    check(not missing, f"{what}: mancano {missing}, ci sono {segments}")
    check.equal(len(segments), len(expected), f"{what}: numero di linee")


def ui_colors(check):
    """One color after the other, following the button at the bottom."""
    path = write_drawing("tre colori.svg", COLORS_SVG)
    with lab_window({"LastFile": str(path)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "ColorPanel"), "True", "con più colori compare la scelta della penna")
        check.equal(window.do("get", "CmbColor"), "Tutti insieme, con una penna sola", "all'inizio una penna sola")
        check.equal(window.eval("CmbColor.Items.Count"), "4", "tre colori più «tutti insieme»")
        check.equal(window.eval("Drawing.Strokes.Count"), "6", "tutte le linee con una penna")
        check.equal(window.do("visible", "OthersLegend"), "False", "nessun altro colore in legenda")
        check.contains(window.do("get", "TxtColorHint"), "Il file ha 3 colori", "spiega come usare più penne")
        window.render("colori_tutti")
        window.do("list", "CmbColor", render_folder / "colori_elenco.png")
        window.do("combo", "CmbColor", "Giallo")
        state = wait_drawn(window)
        check.equal(state["cards"]["CardDrawing"]["summary"], "tre colori.svg (giallo)", "la scheda dice il colore")
        check.equal(window.eval("Drawing.Strokes.Count"), "1", "solo le linee gialle")
        check.equal(window.eval("Drawing.Others.Count"), "5", "le altre restano visibili")
        check.equal(window.do("visible", "OthersLegend"), "True", "la legenda spiega il grigio")
        window.render("colori_giallo")

        prepare_plotter(window)
        state = home(window)
        check.contains(state["details"], "Monta la penna: giallo. Con le frecce", "dice quale penna montare")
        window.render("colori_monta_giallo")
        touch(window, printer, tip=(130.0, 130.0))
        offsets = window.eval("_settings.PenOffsetX"), window.eval("_settings.PenOffsetY")
        state = wait_ready_bar(window, "Disegna su carta")
        window.press("BtnMain")
        state = wait_question(window)
        check.contains(state["questionText"], "tre colori.svg (giallo): ", "la domanda dice il colore")
        check.contains(state["questionText"], "avere il centro nel punto toccato", "e dove va il foglio")
        check("Controlla che la penna" not in state["questionText"], "la penna è quella chiesta: niente dubbi")
        window.press("BtnConfirm")
        state = wait_ready_bar(window, "Cambia penna", 60)
        yellow = [((10, 10), (190, 10)), ((190, 10), (190, 140)), ((190, 140), (10, 140)), ((10, 140), (10, 10))]
        yellow = [(expected_point(window, *a), expected_point(window, *b)) for a, b in yellow]
        check_segments(check, ink_after(printer, 0), yellow, "giallo")
        check.equal(state["title"], "Colore completato", "titolo dopo il giallo")
        check.contains(state["details"], "prossimo colore: rosso", "il prossimo è il rosso")
        check.equal(state["message"], "Giallo è sul foglio, che deve restare dov'è: mancano ancora 2 colori.", "messaggio di fine")
        check.equal(state["cards"]["CardPen"]["summary"], "Da cambiare: rosso", "la scheda della penna")
        check.equal(state["cards"]["CardPen"]["done"], False, "la scheda della penna non è a posto")
        check.equal(state["cards"]["CardDraw"]["summary"], "Giallo completato", "la scheda del disegno")
        check.equal(window.do("visible", "BtnNewSheet"), "True", "si può cambiare foglio")
        window.render("colori_giallo_fatto")

        # Red
        ink_before = len(printer.ink)
        window.press("BtnMain")
        state = wait_question(window)
        check.equal(state["question"], "Monta la penna: rosso", "chiede di montare il rosso")
        check.contains(state["questionText"], "Il foglio deve restare dov'è", "e di non toccare il foglio")
        check(printer.height > 15, f"la penna è lontana dal foglio: {printer.height}")
        window.render("colori_monta_rosso")
        swap_pen(printer, longer=4)
        window.press("BtnConfirm")
        state = wait_ready_bar(window, "Registra contatto")
        check.equal(window.do("get", "CmbColor"), "Rosso", "il colore cambia da solo")
        check.contains(state["details"], "la punta sfiora il foglio", "basta toccare il foglio in un punto")
        check.equal(state["cards"]["CardDrawing"]["summary"], "tre colori.svg (rosso)", "la scheda segue")
        check.equal(window.do("get", "RdoTouchAnywhere"), "True", "contatto: basta l'altezza")
        check.contains(window.do("get", "TxtTouchHint"), "stesso punto di quella di prima", "spiega quando basta")
        starts = [expected_point(window, *point) for point in ((30, 120), (170, 30), (100, 20), (100, 130))]
        check(min(math.dist(printer.tip, start) for start in starts) < 0.06,
              f"la punta aspetta sopra l'inizio di una linea rossa: {printer.tip}")
        window.render("colori_contatto_rosso")
        touch(window, printer, place="RdoTouchAnywhere")
        check.equal((window.eval("_settings.PenOffsetX"), window.eval("_settings.PenOffsetY")), offsets, "posizione della punta invariata")
        state = wait_ready_bar(window, "Disegna su carta")
        window.press("BtnMain")
        state = wait_question(window)
        check.contains(state["questionText"], "con giallo già al suo posto", "la domanda ricorda il colore già fatto")
        window.press("BtnConfirm")
        state = wait_ready_bar(window, "Cambia penna", 60)
        red = [((30, 120), (170, 30)), ((100, 20), (100, 130))]
        red = [(expected_point(window, *a), expected_point(window, *b)) for a, b in red]
        check_segments(check, ink_after(printer, ink_before), red, "rosso")
        check.contains(state["details"], "prossimo colore: blu", "poi il blu")
        check.equal(state["message"], "Rosso è sul foglio, che deve restare dov'è: manca ancora un colore.", "messaggio di fine")
        window.render("colori_rosso_fatto")

        # Blue
        ink_before = len(printer.ink)
        window.press("BtnMain")
        wait_question(window)
        swap_pen(printer, longer=-3)
        window.press("BtnConfirm")
        wait_ready_bar(window, "Registra contatto")
        touch(window, printer, place="RdoTouchAnywhere")
        wait_ready_bar(window, "Disegna su carta")
        question = start_drawing(window)
        check.contains(question, "con giallo e rosso già al loro posto", "la domanda ricorda i colori già fatti")
        state = wait_ready_bar(window, "Un'altra copia", 60)
        blue = [((30, 30), (170, 120)), ((35, 50), (95, 125)), ((60, 25), (160, 25))]
        blue = [(expected_point(window, *a), expected_point(window, *b)) for a, b in blue]
        check_segments(check, ink_after(printer, ink_before), blue, "blu")
        check.equal(state["title"], "Disegno completato", "titolo alla fine")
        check.equal(state["message"], "Disegno completato con tutti i colori: puoi prendere il foglio.", "messaggio finale")
        check.equal(state["cards"]["CardDraw"]["summary"], "Completato", "scheda del disegno alla fine")
        pen = state["cards"]["CardPen"]["summary"]  # The motors may already be off: the height is kept all the same
        check("Contatto registrato" in pen or "altezza ricordata" in pen, f"la penna montata va ancora bene: {pen}")
        window.render("colori_completo")
        window.do("size", 1000, 640)
        window.do("open", "CardDrawing", "yes")
        window.render("colori_completo_piccola")
        window.do("size", 1240, 820)

        # Another copy, on another sheet
        window.press("BtnMain")
        state = wait_question(window)
        check.equal(state["question"], "Monta la penna: giallo", "si riparte dal primo colore")
        check.contains(state["questionText"], "Togli il foglio finito", "e da un foglio nuovo")
        window.press("BtnConfirm")
        state = wait_ready_bar(window, "Registra contatto")
        check.equal(window.eval("_sheet.Count"), "0", "il foglio è di nuovo bianco")
        check.equal(window.do("get", "RdoTouchCenter"), "True", "sul foglio nuovo si tocca di nuovo il centro")
        check.contains(state["details"], "il centro del foglio", "lo dice anche la guida")
        check.equal(window.do("visible", "BtnNewSheet"), "False", "il foglio è già nuovo")
        ink_before = len(printer.ink)
        touch(window, printer, tip=(130.0, 130.0))
        wait_ready_bar(window, "Disegna su carta")
        start_drawing(window)
        wait_ready_bar(window, "Cambia penna", 60)
        check.equal(len(ink_after(printer, ink_before)), 4, "seconda copia: giallo")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_colors_by_hand(check):
    """The colors chosen from the list, one of them interrupted and resumed, and the choice found again."""
    path = write_drawing("a mano.svg", COLORS_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    with lab_window({"LastFile": str(path)}, speedup=200, data_folder=folder) as (window, printer, server):
        wait_drawn(window)
        window.do("combo", "CmbColor", "Blu")
        wait_drawn(window)
        window.do("open", "CardDraw", "yes")
        window.press("BtnSave")
        check.contains(window.do("dialog"), "a mano (blu).gcode", "il file ha il nome del colore")
        get_ready(window, printer, tip=(130.0, 130.0))
        printer.speedup = 6
        wait_ready_bar(window, "Disegna su carta")
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 45, 60, "blu a metà")
        state = window.state()
        check.contains(state["title"], "Disegno in corso: blu", "la barra dice il colore")
        window.press("BtnCancel")
        state = wait_question(window)
        window.press("BtnConfirm")
        state = window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 30, "blu interrotto")
        printer.speedup = 200
        check.equal(state["title"], "Disegno interrotto", "la barra propone di riprendere")
        check.contains(state["details"], "ricomincia questo colore da capo", "o di rifare questo colore")
        check.equal(state["main"], "Disegna su carta", "pulsante per ricominciare")
        window.render("colori_blu_interrotto")

        # Another color before going on with this one
        window.do("open", "CardDrawing", "yes")
        window.do("combo", "CmbColor", "Rosso")
        wait_drawn(window)
        state = wait_ready_bar(window, "Cambia penna")
        check.equal(state["title"], "Cambia la penna", "un altro colore vuole un'altra penna")
        check.contains(state["details"], "Per il colore scelto, rosso", "dice quale")
        check.contains(window.do("get", "BtnResumeDrawing"), "a mano.svg (blu)", "il blu si può ancora riprendere")
        window.press("BtnMain")
        wait_question(window)
        window.press("BtnDecline")
        state = wait_ready_bar(window, "Cambia penna")
        check.equal(window.eval("_mountedPen"), "blu", "con Annulla la penna è ancora quella blu")
        check(window.eval("_session.Contact") not in ("null", ""), "e il contatto è ancora buono")
        window.press("BtnMain")
        wait_question(window)
        swap_pen(printer, longer=2)
        window.press("BtnConfirm")
        wait_ready_bar(window, "Registra contatto")
        touch(window, printer, place="RdoTouchAnywhere")
        wait_ready_bar(window, "Disegna su carta")
        ink_before = len(printer.ink)
        question = start_drawing(window)
        check("non si potrà più continuare" not in question, "il rosso non fa perdere il blu")
        check.contains(question, "Il foglio deve essere rimasto dov'era.", "il foglio non si muove")
        state = wait_ready_bar(window, "Cambia penna", 60)
        check.equal(len(ink_after(printer, ink_before)), 2, "rosso disegnato")
        check.contains(state["details"], "prossimo colore: giallo", "poi il giallo, che è il più chiaro rimasto")

        # Back to blue, from where it stopped
        window.do("open", "CardDrawing", "yes")
        window.do("combo", "CmbColor", "Blu")
        wait_drawn(window)
        window.press("BtnMain")
        state = wait_question(window)
        check.equal(state["question"], "Monta la penna: blu", "di nuovo il blu")
        swap_pen(printer, longer=-2)
        window.press("BtnConfirm")
        wait_ready_bar(window, "Registra contatto")
        touch(window, printer, place="RdoTouchAnywhere")
        state = wait_ready_bar(window, "Disegna su carta")
        check.equal(state["title"], "Disegno interrotto", "il blu è da riprendere")
        window.do("open", "CardDraw", "yes")
        window.press("BtnResumeDrawing")
        state = wait_question(window)
        check.equal(state["question"], "Riprendere il disegno?", "domanda di ripresa")
        window.press("BtnConfirm")
        state = wait_ready_bar(window, "Cambia penna", 60)
        blue = [((30, 30), (170, 120)), ((35, 50), (95, 125)), ((60, 25), (160, 25))]
        blue = [(expected_point(window, *a), expected_point(window, *b)) for a, b in blue]
        jobs = [(begin, end) for begin, end, height, is_job in printer.ink if is_job]
        for begin, end in blue:
            covered = [line for line in jobs if all(
                abs(math.dist(begin, point) + math.dist(point, end) - math.dist(begin, end)) < 0.06 for point in line)]
            ends = [point for line in covered for point in line]
            reached = all(any(math.dist(corner, point) < 0.06 for point in ends) for corner in (begin, end))
            check(reached, f"linea blu completa: {begin} -> {end}: {covered}")
        check.equal(window.do("visible", "ResumePanel"), "False", "niente più da riprendere")
        check.contains(state["details"], "prossimo colore: giallo", "manca solo il giallo")
        window.render("colori_blu_ripreso")

        # A new sheet before the end: from the first color
        window.do("open", "CardDrawing", "yes")
        window.press("BtnNewSheet")
        state = wait_ready_bar(window, "Cambia penna")
        check.equal(window.do("get", "CmbColor"), "Giallo", "foglio nuovo: si riparte dal primo colore")
        check.equal(window.eval("_sheet.Count"), "0", "niente sul foglio nuovo")
        check.equal(window.do("visible", "ResumePanel"), "False", "niente da riprendere sul foglio nuovo")
        check.equal(state["title"], "Cambia la penna", "è montata quella blu")

        # The mounted one again, chosen by hand: no change of pen
        window.do("combo", "CmbColor", "Blu")
        wait_drawn(window)
        state = wait_ready_bar(window, "Disegna su carta")
        summary = window.state()["cards"]["CardPen"]["summary"]
        check(re.search("Contatto registrato|altezza ricordata", summary) is not None, f"il contatto del blu è ancora buono: {summary}")
        window.press("BtnMain")
        state = wait_question(window)
        check.contains(state["questionText"], "stare dov'era quando la penna ne ha toccato il centro", "foglio nuovo dove stava l'altro")
        window.press("BtnDecline")
        window.do("combo", "CmbColor", 0)
        state = wait_drawn(window)
        check.equal(window.eval("Drawing.Strokes.Count"), "6", "di nuovo tutte insieme")
        check.equal(state["main"], "Disegna su carta", "con una penna sola non si cambia")
        window.do("combo", "CmbColor", "Rosso")
        wait_drawn(window)
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        window.do("close")
        time.sleep(1)
    window = WindowDriver(data_folder=folder, printer="127.0.0.1:1")
    try:
        wait_drawn(window)
        check.equal(window.do("get", "CmbColor"), "Rosso", "il colore scelto si ritrova")
        check.equal(window.eval("Drawing.Strokes.Count"), "2", "con le sue linee")
        other = write_drawing("altro disegno.svg", COLORS_SVG.replace("red", "green"))
        open_and_wait(window, other)
        check.equal(window.do("get", "CmbColor"), "Tutti insieme, con una penna sola", "un altro file riparte da tutti insieme")
        check.equal(window.do("log"), "", "nessun errore imprevisto")
    finally:
        window.close()


CARD_SVG = """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="180mm" height="120mm" viewBox="0 0 180 120">
<defs><path id="giro" d="M58 74a32 32 0 0 1 64 0"/></defs>
<style>.nota { font: italic 6px Georgia, serif; } text { fill: black; }</style>
<rect x="4" y="4" width="172" height="112" rx="6" fill="none" stroke="black"/>
<text x="90" y="24" font-size="14" font-family="Arial" font-weight="bold" text-anchor="middle">Buon compleanno</text>
<circle cx="90" cy="74" r="30" fill="none" stroke="black"/>
<text font-size="7" font-family="Verdana" text-anchor="middle"><textPath xlink:href="#giro" startOffset="50%">tanti auguri di cuore</textPath></text>
<text x="90" y="70" font-size="16" font-family="Carattere Inesistente" text-anchor="middle">40<tspan x="90" dy="1em" font-size="8">anni</tspan></text>
<text class="nota" x="12" y="108">dai tuoi amici, <tspan font-weight="bold">22 dicembre</tspan></text>
<image x="140" y="60" width="20" height="20" xlink:href="data:image/png;base64,AAAA"/>
</svg>"""


def ui_svg_texts(check):
    star = write_drawing("senza_testi.svg", STAR_SVG)
    card = write_drawing("biglietto.svg", CARD_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "TxtDrawingWarning"), "False", "senza testi nessun avviso")
        state = open_soon(window, card)
        check.equal(window.do("visible", "TxtDrawingWarning"), "True", "l'avviso c'è")
        warning = window.do("get", "TxtDrawingWarning")
        lines = warning.splitlines()
        check.equal(len(lines), 2, f"un avviso per riga: {warning}")
        check.contains(warning, "«Carattere Inesistente» non è installato", "dice quale carattere manca")
        check.contains(warning, "1 immagine non viene disegnata", "dice che cosa non si disegna")
        strokes = int(window.eval("Drawing.Strokes.Count"))
        check(strokes > 60, f"le lettere sono diventate tratti: {strokes}")
        window.do("open", "CardDrawing", "yes")
        window.render("testi_svg")
        window.render("testi_svg_grande", 2)

        window.press("ChkRealSize")
        wait_drawn(window)
        check(abs(number_of(window, "Drawing.Width") - 172) < 0.1, f"misure reali anche con i testi: {window.eval('Drawing.Width')}")
        window.press("ChkRealSize")
        wait_drawn(window)

        get_ready(window, printer, tip=(130.0, 130.0))
        start = len(printer.ink)
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Completed", 60, "disegno finito")
        drawn = [point for begin, end, height, is_job in printer.ink[start:] if is_job for point in (begin, end)]
        left = min(x for x, y in drawn)
        right = max(x for x, y in drawn)
        width = number_of(window, "Drawing.Width")
        check(abs((right - left) - width) < 0.2, f"inchiostro largo come il disegno: {right - left:.2f} e {width:.2f}")
        check.equal(bad_events(printer), [], "nessun errore della stampante")

        open_soon(window, star)
        check.equal(window.do("visible", "TxtDrawingWarning"), "False", "con un altro file l'avviso sparisce")


CARD_FRAME_SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 50">
<rect x="0" y="0" width="100" height="50" fill="none" stroke="black"/><path d="M0 0 L100 50" stroke="black"/></svg>"""


def drawing_box(window):
    names = ("Drawing.MinX", "Drawing.MinY", "Drawing.MaxX", "Drawing.MaxY")
    return tuple(number_of(window, name) for name in names)


def check_place(check, window, left, top, what):
    """The distance of the drawing from the left and the top of the sheet of 200 x 150 mm."""
    box = drawing_box(window)
    real = box[0] - 30, 205 - box[3]
    check(math.dist(real, (left, top)) < 0.03, f"{what}: {real} invece di {(left, top)}")


def position_fields(window):
    return window.do("get", "TxtLeft"), window.do("get", "TxtTop")


def ui_position(check):
    path = write_drawing("cornice.svg", CARD_FRAME_SVG)
    other = write_drawing("cornice2.svg", CARD_FRAME_SVG.replace("50 L100 50", "0 L100 50"))
    folder = lab / "data" / uuid.uuid4().hex[:10]
    with lab_window({"LastFile": str(path)}, speedup=200, data_folder=folder) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "PositionPanel"), "True", "col disegno c'è la posizione")
        check.equal(position_fields(window), ("15", "32,5"), "disegno largo quanto i margini")
        check.equal(window.do("enabled", "TxtLeft"), "False", "di lato non c'è spazio")
        check.contains(window.do("tooltip", "TxtLeft"), "occupa tutta la larghezza", "dice perché")
        check.equal(window.do("enabled", "TxtTop"), "True", "in altezza sì")
        check.equal(window.do("visible", "BtnCenter"), "False", "è già al centro")
        window.render("posizione_piena")

        window.do("slider", "SliderSize", 50)
        wait_drawn(window)
        check.equal(position_fields(window), ("57,5", "53,8"), "al centro, a metà grandezza")
        check.equal(window.do("enabled", "TxtLeft"), "True", "ora c'è spazio anche di lato")

        # Written by the user, one digit after the other
        window.set("TxtLeft", "2")
        wait_drawn(window)
        check_place(check, window, 15, 53.75, "con «2» si ferma al margine")
        check.equal(position_fields(window)[0], "2", "mentre scrive il campo resta suo")
        window.set("TxtLeft", "20")
        wait_drawn(window)
        check_place(check, window, 20, 53.75, "con «20» è a 20 mm")
        check.equal(position_fields(window), ("20", "53,8"), "campi dopo «20»")
        check.equal(window.do("visible", "BtnCenter"), "True", "compare «Centra»")
        window.set("TxtLeft", "")
        wait_drawn(window)
        check_place(check, window, 20, 53.75, "con il campo vuoto non si muove")
        check.equal(position_fields(window)[0], "", "il campo resta vuoto mentre scrive")
        window.do("leave", "TxtLeft")
        check.equal(position_fields(window)[0], "20", "uscendo dal campo torna il valore vero")
        window.set("TxtTop", "17,25")
        wait_drawn(window)
        check_place(check, window, 20, 17.25, "decimali con la virgola")
        window.set("TxtTop", "18.5")
        wait_drawn(window)
        check_place(check, window, 20, 18.5, "decimali col punto")
        window.set("TxtTop", "abc")
        wait_drawn(window)
        check_place(check, window, 20, 18.5, "le lettere non spostano")
        window.do("key", "TxtTop", "Return")
        check.equal(position_fields(window)[1], "18,5", "Invio rimette il valore vero")
        window.set("TxtTop", "500")
        wait_drawn(window)
        check_place(check, window, 20, 92.5, "oltre il margine si ferma")
        window.do("key", "TxtTop", "Return")
        check.equal(position_fields(window)[1], "92,5", "Invio dice dove si è fermato")
        window.set("TxtTop", "-3")
        wait_drawn(window)
        check_place(check, window, 20, 15, "un numero negativo si ferma al margine")
        window.do("leave", "TxtTop")
        check.equal(position_fields(window)[1], "15", "e poi lo dice")
        window.render("posizione_scritta")

        # The size changes: the center stays where it is, as far as there is room
        window.do("slider", "SliderSize", 100)
        wait_drawn(window)
        check_place(check, window, 15, 15, "ingrandito resta nei margini")
        window.do("slider", "SliderSize", 50)
        wait_drawn(window)
        check_place(check, window, 20, 15, "rimpicciolito torna dov'era")
        window.press("BtnCenter")
        wait_drawn(window)
        check_place(check, window, 57.5, 53.75, "«Centra»")
        check.equal(position_fields(window), ("57,5", "53,8"), "campi dopo «Centra»")
        check.equal(window.do("visible", "BtnCenter"), "False", "al centro «Centra» sparisce")

        # With the mouse
        info = window.state()["info"]
        check.equal(window.do("drag", 130, 130, 150.3, 140.2, "hold"), "taken SizeAll", "il mouse prende il disegno")
        state = window.state()
        check.equal(state["info"], "A 78 mm da sinistra e 44 mm dall'alto", "mentre si sposta dice dove va")
        check.equal(position_fields(window), ("78", "44"), "i campi seguono il mouse")
        check_place(check, window, 57.5, 53.75, "le linee vere non cambiano ancora")
        window.render("posizione_trascinata")
        window.do("leave_mouse")
        wait_drawn(window)
        check_place(check, window, 78, 44, "lasciato il mouse resta lì")
        check.equal(window.eval("Preview._move.X"), "0", "niente spostamento doppio")
        check.equal(position_fields(window), ("78", "44"), "campi dopo il mouse")
        check(window.state()["info"].split("·")[0] == info.split("·")[0], "torna il riepilogo del disegno")

        window.do("drag", 150, 140, 100, 100, "hold")
        window.do("key", "", "Escape")
        state = window.state()
        check.equal(window.eval("Preview.DraggedTo"), "null", "Esc lascia il disegno")
        check.equal(position_fields(window), ("78", "44"), "Esc rimette la posizione di prima")
        window.do("leave_mouse")
        wait_drawn(window)
        check_place(check, window, 78, 44, "dopo Esc non si è mosso")
        window.do("drag", 150, 140, 100, 100, "cancel")
        wait_drawn(window)
        check_place(check, window, 78, 44, "perso il mouse non si è mosso")

        check.equal(window.do("drag", 60, 80, 90, 90), "free null", "fuori dal disegno il mouse non prende niente")
        window.do("drag", 150, 140, 150.2, 140.1)
        wait_drawn(window)
        check_place(check, window, 78, 44, "un clic non sposta")
        window.do("drag", 150, 140, 131, 131.5, "hold")
        check.equal(window.eval("Preview.DraggedTo").replace("-", ""), "(0,00, 0,00)", "vicino al centro ci si aggancia")
        window.render("posizione_centro")
        window.do("leave_mouse")
        wait_drawn(window)
        check_place(check, window, 57.5, 53.75, "agganciato al centro")
        window.do("drag", 130, 130, 500, -500)
        wait_drawn(window)
        check_place(check, window, 100, 92.5, "trascinato oltre i margini si ferma nell'angolo")

        # Rotated, it stays in the same place of the sheet as far as there is room
        window.press("BtnRotate")
        wait_drawn(window)
        box = drawing_box(window)
        check(box[2] <= 215.01 and box[1] >= 69.99, f"girato resta nei margini: {box}")
        for _ in range(3):
            window.press("BtnRotate")
        wait_drawn(window)
        check_place(check, window, 100, 92.5, "quattro giri: come prima")

        # With the view enlarged the mouse moves the view
        window.do("wheel", "Preview", 480)
        middle = window.eval("Preview._center")
        check.contains(window.do("drag", 130, 130, 100, 160), "taken", "ingrandito il mouse sposta la vista")
        check(window.eval("Preview._center") != middle, f"la vista si è spostata: {middle} {window.eval('Preview._center')}")
        wait_drawn(window)
        check_place(check, window, 100, 92.5, "il disegno no")
        window.do("wheel", "Preview", -4800)

        # The simulation stops
        window.press("BtnSimulate")
        window.do("drag", 170, 90, 150, 120)
        check.equal(window.eval("_simulatedSeconds"), "null", "spostando il disegno la simulazione si ferma")
        wait_drawn(window)
        place = drawing_box(window)
        window.do("close")
        time.sleep(1)

    window = WindowDriver(data_folder=folder, printer="127.0.0.1:1")
    try:
        window.wait_until(lambda s: s["info"] != "", 15, "disegno ripreso")
        check.equal(drawing_box(window), place, "riaprendo la posizione resta")
        open_soon(window, other)
        check_place(check, window, 57.5, 53.75, "un altro file parte dal centro")

        # No room at all
        square = write_drawing("piena.svg", CARD_FRAME_SVG.replace("0 0 100 50", "0 0 170 120")
                               .replace('width="100" height="50"', 'width="170" height="120"').replace("L100 50", "L170 120"))
        open_soon(window, square)
        window.do("slider", "SliderSize", 100)
        wait_drawn(window)
        check.equal((window.do("enabled", "TxtLeft"), window.do("enabled", "TxtTop")), ("False", "False"), "nessuno spazio: campi spenti")
        window.do("drag", 130, 130, 150, 150)
        state = window.state()
        check.equal(state["message"], "Il disegno riempie lo spazio tra i margini: riducilo per spostarlo.", "dice perché non si sposta")
        check.equal(state["messageIcon"], "Info", "è solo un'informazione") if state["messageIcon"] in ("Info", "Warning") else None
        wait_drawn(window)
        check_place(check, window, 15, 15, "resta al suo posto")

        # An empty drawing has no position
        window.press("BtnWriteText")
        wait_drawn(window)
        check.equal(window.do("visible", "PositionPanel"), "False", "senza disegno non c'è la posizione")
        check.equal(window.do("drag", 130, 130, 150, 150), "free null", "e niente da trascinare")
    finally:
        window.close()


def ui_position_job(check):
    path = write_drawing("cornice.svg", CARD_FRAME_SVG)
    with lab_window({"LastFile": str(path)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        window.do("slider", "SliderSize", 50)
        wait_drawn(window)
        window.set("TxtLeft", "20")
        window.set("TxtTop", "17")
        wait_drawn(window)
        check_place(check, window, 20, 17, "posizione scelta")
        get_ready(window, printer, tip=(130.0, 130.0))
        check_place(check, window, 20, 17, "registrare il contatto non la cambia")
        printer.speedup = 4
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 10, 40, "disegno avviato")
        check.contains(window.do("drag", 60, 170, 120, 130), "free", "durante il disegno non si trascina")
        window.render("posizione_durante")
        printer.speedup = 200
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        points = ink_of_job(printer)
        box = [
            min(point[0] for point in points), min(point[1] for point in points),
            max(point[0] for point in points), max(point[1] for point in points)]
        expected = [50, 145.5, 135, 188]
        check(math.dist(box, expected) < 0.1, f"inchiostro nel posto scelto: {box} invece di {expected}")

        # With the ink on the preview the drawing can go elsewhere: it is another one
        window.do("drag", 90, 165, 150, 120)
        state = wait_drawn(window)
        check.equal(drawn_strokes(window), 0, "spostandolo è un disegno nuovo")
        check.equal(state["title"], "Tutto pronto", "pronto per rifarlo altrove")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")

    # With other colors on the sheet it has to stay where it is
    path = write_drawing("tre colori.svg", COLORS_SVG)
    with lab_window({"LastFile": str(path)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        window.do("slider", "SliderSize", 40)
        window.do("combo", "CmbColor", "Giallo")
        wait_drawn(window)
        window.set("TxtLeft", "30")
        window.set("TxtTop", "25")
        wait_drawn(window)
        check_place(check, window, 30, 25, "posizione di un colore")
        get_ready(window, printer, tip=(130.0, 130.0))
        start_drawing(window)
        state = wait_ready_bar(window, "Cambia penna", 60)
        check.equal((window.do("enabled", "TxtLeft"), window.do("enabled", "TxtTop")), ("False", "False"), "campi spenti")
        check.contains(window.do("tooltip", "TxtLeft"), "Gli altri colori sono già sul foglio", "dice perché")
        check.equal(window.do("visible", "BtnCenter"), "False", "niente «Centra»")
        check.contains(window.do("drag", 80, 170, 120, 130), "free", "il mouse non lo prende")
        window.render("posizione_bloccata")
        ink_before = len(printer.ink)
        window.press("BtnMain")
        wait_question(window)
        swap_pen(printer, longer=2)
        window.press("BtnConfirm")
        wait_ready_bar(window, "Registra contatto")
        touch(window, printer, place="RdoTouchAnywhere")
        wait_ready_bar(window, "Disegna su carta")
        check_place(check, window, *(lambda box: (box[0] - 30, 205 - box[3]))(drawing_box(window)), "posizione del rosso")
        start_drawing(window)
        wait_ready_bar(window, "Cambia penna", 60)
        scale = number_of(window, "Drawing.Scale")
        red = [((30, 120), (170, 30)), ((100, 20), (100, 130))]
        red = [tuple((60 + (x - 10) * scale, 180 - (y - 10) * scale) for x, y in line) for line in red]
        check_segments(check, ink_after(printer, ink_before), red, "il rosso cade dove deve")
        window.press("BtnNewSheet")
        wait_drawn(window)
        check.equal(window.do("enabled", "TxtLeft"), "True", "su un foglio nuovo si può spostare")
        check.contains(window.do("drag", 80, 170, 120, 130), "taken", "anche col mouse")
        wait_drawn(window)
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


FILL_SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 150">
<rect width="200" height="150" fill="#ffffff"/>
<rect x="10" y="10" width="180" height="130" fill="none" stroke="#000000"/>
<rect x="25" y="25" width="70" height="50" fill="#d62728"/>
<circle cx="135" cy="60" r="30" fill="#1f4fbf"/>
<rect x="70" y="60" width="60" height="60" fill="#ffd400"/>
<circle cx="50" cy="45" r="10" fill="white"/>
</svg>
"""


def distance_to_ink(segments, points, cell=4.0):
    """How far each point is from the nearest line drawn. The lines are kept by zone, or a filled drawing takes minutes."""
    zones = collections.defaultdict(set)
    for number, (begin, end) in enumerate(segments):
        pieces = max(1, math.ceil(math.dist(begin[:2], end[:2]) / (cell / 2)))
        for piece in range(pieces + 1):
            x = begin[0] + (end[0] - begin[0]) * piece / pieces
            y = begin[1] + (end[1] - begin[1]) * piece / pieces
            zones[math.floor(x / cell), math.floor(y / cell)].add(number)
    if not zones:
        return [math.inf] * len(points)

    columns = [column for column, _ in zones]
    rows = [row for _, row in zones]
    borders = min(columns), max(columns), min(rows), max(rows)
    return [distance_to_nearest(segments, zones, borders, point, cell) for point in points]


def distance_to_nearest(segments, zones, borders, point, cell):
    middle = math.floor(point[0] / cell), math.floor(point[1] / cell)
    farthest = max(
        abs(middle[0] - borders[0]), abs(middle[0] - borders[1]),
        abs(middle[1] - borders[2]), abs(middle[1] - borders[3]))
    nearest = math.inf
    seen = set()
    for ring in range(farthest + 1):
        # Whatever is in the rings still to look at is farther than this
        if nearest <= (ring - 1) * cell - cell / 4:
            break
        for zone in ring_of(middle, ring):
            for number in zones.get(zone, ()):
                if number not in seen:
                    seen.add(number)
                    nearest = min(nearest, distance_to_line(point, *segments[number]))
    return nearest


def ring_of(middle, ring):
    column, row = middle
    if ring == 0:
        yield middle
        return
    for step in range(-ring, ring + 1):
        yield column + step, row - ring
        yield column + step, row + ring
    for step in range(-ring + 1, ring):
        yield column - ring, row + step
        yield column + ring, row + step


def distance_to_line(point, begin, end):
    dx, dy = end[0] - begin[0], end[1] - begin[1]
    length = dx * dx + dy * dy
    part = 0.0
    if length > 0:
        part = max(0.0, min(1.0, ((point[0] - begin[0]) * dx + (point[1] - begin[1]) * dy) / length))
    return math.hypot(point[0] - begin[0] - part * dx, point[1] - begin[1] - part * dy)


def points_of(window, is_inside, step=1.7):
    """The points of FILL_SVG chosen by a function, where they are on the bed."""
    found = []
    y = 10.0
    while y <= 140:
        x = 10.0
        while x <= 190:
            if is_inside(x, y):
                found.append(expected_point(window, x, y))
            x += step
        y += step
    return found


def in_red(x, y, border):
    """The red that is seen, without a strip along its borders."""
    is_in_box = 25 + border < x < 95 - border and 25 + border < y < 75 - border
    is_under_yellow = x > 70 - border and y > 60 - border
    return is_in_box and not is_under_yellow and math.dist((x, y), (50, 45)) > 10 + border


def ui_fill(check):
    """The inside of the shapes: what the panel offers, what is seen and what the pen does."""
    shapes = write_drawing("forme piene.svg", FILL_SVG)
    lines_only = write_drawing("senza forme.svg", COLORS_SVG)
    picture = write_drawing("foto per riempimento.png", make_gray_picture(90, 300, 200, 40))
    folder = lab / "data" / uuid.uuid4().hex[:10]
    with lab_window({"LastFile": str(shapes)}, speedup=200, data_folder=folder) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "FillPanel"), "True", "con le forme si sceglie l'interno")
        check.equal(window.do("get", "TxtFillLabel"), "Interno delle forme", "titolo della scelta")
        check.equal(window.do("get", "RdoFillNone"), "True", "all'inizio solo i contorni")
        check.equal(window.eval("Drawing.Strokes.Count"), "5", "cinque contorni")
        box = [number_of(window, f"Drawing.{side}") for side in ("MinX", "MinY", "MaxX", "MaxY")]
        seconds = number_of(window, "_plan.Seconds")
        window.render("riempimento_vuoto")
        window.do("tooltips", render_folder / "riempimento_suggerimenti.png", "RdoFillNone", "RdoFillHatching", "RdoFillSolid")

        window.press("RdoFillHatching")
        wait_drawn(window)
        hatched = int(window.eval("Drawing.Strokes.Count"))
        check(hatched > 40, f"il tratteggio aggiunge linee: {hatched}")
        check.equal([number_of(window, f"Drawing.{side}") for side in ("MinX", "MinY", "MaxX", "MaxY")], box, "il disegno resta dov'è")
        hatched_seconds = number_of(window, "_plan.Seconds")
        check(hatched_seconds > seconds, "col tratteggio serve più tempo")
        window.render("riempimento_tratteggio")

        window.press("RdoFillSolid")
        wait_drawn(window)
        solid_seconds = number_of(window, "_plan.Seconds")
        check(solid_seconds > hatched_seconds, "pieno serve ancora più tempo")
        check.note(f"durate stimate: vuoto {seconds:.0f} s, tratteggio {hatched_seconds:.0f} s, pieno {solid_seconds:.0f} s")
        window.render("riempimento_pieno")
        window.press("RdoFine")
        wait_drawn(window)
        check(number_of(window, "_plan.Seconds") > solid_seconds * 1.5, "con una punta più sottile servono più linee")
        window.render("riempimento_pieno_fine")
        window.press("RdoMarker")
        wait_drawn(window)
        check.equal(window.do("get", "RdoFillSolid"), "True", "cambiando punta il riempimento resta")

        # One color
        names = [window.eval(f"CmbColor.Items[{i}].Name") for i in range(int(window.eval("CmbColor.Items.Count")))]
        check.note("colori in elenco:", names)
        window.do("combo", "CmbColor", "Rosso")
        state = wait_drawn(window)
        check.equal(state["cards"]["CardDrawing"]["summary"], "forme piene.svg (rosso)", "la scheda dice il colore")
        window.render("riempimento_rosso")
        get_ready(window, printer, tip=(130.0, 130.0))
        start_drawing(window)
        state = wait_ready_bar(window, "Cambia penna", 120)
        check.contains(state["details"], "prossimo colore: ", "poi si cambia penna")
        ink = ink_after(printer, 0)
        inside = points_of(window, lambda x, y: in_red(x, y, 0.3))
        far = distance_to_ink(ink, inside)
        check(len(inside) > 800 and max(far) < 0.5, f"il rosso copre tutto: {len(inside)} punti, il più lontano a {max(far):.2f} mm")
        under_yellow = points_of(window, lambda x, y: x > 72 and y > 62)
        in_white = points_of(window, lambda x, y: math.dist((x, y), (50, 45)) < 8)
        beyond = points_of(window, lambda x, y: not (23 < x < 97 and 23 < y < 77))
        check(min(distance_to_ink(ink, under_yellow)) > 1, "niente rosso sotto il giallo")
        check(min(distance_to_ink(ink, in_white)) > 1, "niente rosso nel cerchio bianco")
        check(min(distance_to_ink(ink, beyond)) > 1, "niente rosso fuori dal rettangolo")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        window.render("riempimento_rosso_fatto")

        # What has nothing to fill
        open_and_wait(window, lines_only)
        wait_drawn(window)
        check.equal(window.do("visible", "FillPanel"), "False", "un SVG di sole linee non ha interni")
        check.equal(window.eval("Drawing.Strokes.Count"), "6", "le linee restano quelle")
        open_soon(window, picture)
        check.equal(window.do("visible", "FillPanel"), "False", "un'immagine ha i suoi stili")
        check.equal(window.do("visible", "ImagePanel"), "True", "stili dell'immagine")

        # Letters
        window.press("BtnWriteText")
        write_text(window, "Ciao Bello!")
        check.equal(window.do("visible", "FillPanel"), "False", "le lettere fatte dalla penna sono già linee")
        window.do("combo", "CmbFont", "Arial")
        wait_drawn(window)
        check.equal(window.do("visible", "FillPanel"), "True", "le lettere col contorno si possono riempire")
        check.equal(window.do("get", "TxtFillLabel"), "Interno delle lettere", "titolo per il testo")
        window.render("riempimento_lettere_piene")
        window.press("RdoFillHatching")
        wait_drawn(window)
        window.render("riempimento_lettere_tratteggio")
        window.do("size", 1000, 640)
        window.do("open", "CardDrawing", "yes")
        window.do("scroll", 260)
        window.render("riempimento_piccola")
        window.do("size", 1240, 820)
        info = window.do("get", "TxtDrawingInfo")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
        window.do("close")
        time.sleep(1)
    window = WindowDriver(data_folder=folder, printer="127.0.0.1:1")
    try:
        wait_drawn(window)
        time.sleep(1.5)
        wait_drawn(window)
        check.equal(window.do("get", "RdoFillHatching"), "True", "riempimento ritrovato riaprendo")
        check.equal(window.do("get", "TxtDrawingInfo"), info, "stesso disegno riaprendo")
        check.equal(window.do("log"), "", "nessun errore imprevisto riaprendo")
    finally:
        window.close()
