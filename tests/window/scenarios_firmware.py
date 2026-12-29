"""Scenarios of the firmware of the SparkX i7: what it does without saying it, and how the pen stays safe anyway.

They always ask for the habits of Creality, whatever LAB_FIRMWARE says: see the beginning of simulator.py."""

import re
import time

import simulator
from laboratory import bad_events, get_ready, home, is_quiet, lab_window, prepare_plotter, start_drawing, touch
from scenarios_basic import ink_after, number_of, STAR_SVG, wait_drawn, wait_question, write_drawing
from scenarios_functions import restore_printing
from scenarios_motors import heights_of, homings, run_job, turn_motors_off, WAKING
from scenarios_resume import (
    CENTER, count_missing, draw_until, find_place, FRAME, LINES, open_lines, points_along, wait_completed,
)

LEVELING_CFG = simulator.CREALITY_PRINTER_CFG.replace("[virtual_sdcard]\n", "[virtual_sdcard]\nforced_leveling: true\n")

# What the printer answers in plotter mode to who is not the program
REFUSAL = "Stampante pronta per la penna"

# How a 3D print begins, whatever has sliced it
PRINT_FILE = b"""; pezzo.gcode
M140 S60
M104 S140
G28
G1 Z0.2 F600
G1 X50 Y50 F3000
G1 X200 Y50 F3000
"""


def look_at_printer(window):
    """Presses «Controlla la stampante» and gives its answer."""
    window.do("open", "CardPrinter", "yes")
    window.wait_until(lambda s: "BtnCheckPrinter" in s["usable"], 30, "pulsante Controlla la stampante")
    window.press("BtnCheckPrinter")
    return window.wait_until(lambda s: s["question"], 20, "esito del controllo")


def writings(printer):
    """What has been asked to the printer, besides reading it."""
    return [path for method, path in list(printer.requests) if method != "GET"]


def ui_check_printer(check):
    """The first look at a printer: it only reads, and says what is good and what is not."""
    with lab_window(printer_options={"is_creality": True}) as (window, printer, server):
        state = look_at_printer(window)
        check.equal(state["question"], "La stampante va bene per la penna", "titolo")
        for part in ("✓  Risponde. Klipper", "✓  È ferma e pronta.", "Home Z di fabbrica", "comando che protegge la penna",
                     "X e Y sono azzerati: il programma lo verifica", "sensore del filamento si può disattivare", "Corsa degli assi: X da -8 a 260"):
            check.contains(state["questionText"], part, "elenco")
        check("✕" not in state["questionText"] and "!  " not in state["questionText"], "niente che non vada")
        window.render("controllo_stampante")
        window.press("BtnConfirm")
        window.wait_until(lambda s: "Rapporto copiato" in s["message"], 5, "copiato")
        report = window.do("copied")
        for part in ("controllo del", "[bene]", "[force_move]", "enable_force_move: True", "[homing_override]", "_HOME_Z", "[idle_timeout]"):
            check.contains(report, part, "rapporto")
        saved = (window.data / "SparkXPenPlotter" / "controllo_stampante.txt").read_text(encoding="utf-8")
        check.equal(saved.replace("\r", ""), report.replace("\r", ""), "lo stesso rapporto è nel file")
        check.equal(writings(printer), [], "ha soltanto letto")

        # A 3D print has just ended, or somebody has begun to heat it from its screen
        printer.pen_mounted = False
        printer.extruder_target, printer.bed_target = 200.0, 60.0
        state = look_at_printer(window)
        check.contains(state["questionText"], "!  L'ugello è acceso a 200 °C", "ugello caldo")
        check.contains(state["questionText"], "!  Il piatto è acceso a 60 °C", "piatto caldo")
        window.press("BtnDecline")
        check.equal((printer.extruder_target, printer.bed_target), (200, 60), "in modalità stampa 3D non li spegne nessuno")
        printer.extruder_target, printer.bed_target = 0.0, 0.0

        # Also while the printer is making something else
        printer.gcodes["pezzo.gcode"] = b"G28\n" + b"G4 P1000\n" * 4000
        printer.by_hand("SDCARD_PRINT_FILE FILENAME=pezzo.gcode")
        window.wait_until(lambda s: s["status"] == "Al lavoro", 20, "stampa di altri")
        asked = len(printer.commands)
        state = look_at_printer(window)
        check.contains(state["questionText"], "Sta eseguendo pezzo.gcode", "funziona anche durante una stampa")
        window.press("BtnDecline")
        check.equal(printer.commands[asked:], [], "senza chiederle niente")
        check.equal(writings(printer), [], "e senza scrivere niente")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_check_unfit_printer(check):
    """A printer that cannot protect the pen is told, and left exactly as it was."""
    options = {
        "is_creality": True,
        "sensorless": simulator.CREALITY_SENSORLESS.replace(simulator.FORCE_MOVE, ""),
        "printer_cfg": simulator.CREALITY_PRINTER_CFG.replace("filament_switch_sensor filament_sensor", "filament_switch_sensor sensore"),
    }
    with lab_window(printer_options=options) as (window, printer, server):
        before = dict(printer.config)
        state = look_at_printer(window)
        check.equal(state["question"], "La stampante non è adatta alla penna, per ora", "titolo")
        check.contains(state["questionText"], "✕  Non accetta il comando che protegge la penna", "manca force_move")
        check.contains(state["questionText"], "✕  Il sensore del filamento ha un nome che il programma non conosce", "sensore con un altro nome")
        window.render("controllo_non_adatta")
        window.press("BtnDecline")

        window.press("BtnPreparePlotter")
        wait_question(window)
        window.press("BtnConfirm")
        state = window.wait_until(lambda s: s["message"] and is_quiet(s), 30, "rifiuto")
        check.contains(state["message"], "non è stata modificata", "«Prepara plotter» si ferma prima di toccarla")
        check.equal(dict(printer.config), before, "i file sono quelli di prima, senza copie")
        check.equal(printer.commands, [], "e Klipper non si è riavviato")


def ui_forced_leveling(check):
    """Some printers of Creality feel the whole bed before the first file: with the pen they must not."""
    star = write_drawing("stella_livellamento.svg", STAR_SVG)
    options = {"is_creality": True, "printer_cfg": LEVELING_CFG}
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        original = dict(printer.config)
        state = look_at_printer(window)
        check.contains(state["questionText"], "!  Tasta tutto il piatto", "il controllo lo dice")
        window.press("BtnDecline")

        # Protected by hand or by an older version: it is not enough
        block = printer.config["sensorless.cfg"].decode().replace("PRES_CHECK", "SET_KINEMATIC_POSITION Z=25.0 SET_HOMED=Z")
        printer.config["sensorless.cfg"] = block.encode()
        printer.restart(off_seconds=3)
        window.wait_until(lambda s: s["mode"] == "Plotter · da aggiornare", 40, "protezione incompleta")
        printer.config["sensorless.cfg"] = original["sensorless.cfg"]
        printer.restart(off_seconds=3)
        window.wait_until(lambda s: s["mode"] == "Stampa 3D", 40, "di nuovo di fabbrica")

        prepare_plotter(window)
        check.contains(printer.config["printer.cfg"].decode(), "forced_leveling: false # true without the pen", "«Prepara plotter» lo disattiva")
        get_ready(window, printer)
        start_drawing(window)
        wait_completed(window, printer, 0, 60)
        check(len(ink_after(printer, 0)) > 5, "il disegno c'è")
        check.equal(bad_events(printer), [], "il piatto non è stato toccato")

        printer.pen_mounted = False
        state, _ = restore_printing(window)
        check.equal(state["mode"], "Stampa 3D", "ripristinata")
        for name in ("sensorless.cfg", "printer.cfg"):
            check.equal(printer.config[name], original[name], f"{name} com'era")


def ui_print_refused(check):
    """A 3D print started with the printer still set up for the pen stops before anything moves."""
    star = write_drawing("stella_stampa.svg", STAR_SVG)
    options = {"is_creality": True}
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        get_ready(window, printer)
        start_drawing(window)
        wait_completed(window, printer, 0, 60)
        window.press("BtnCloseMessage")
        place = list(printer.real)

        printer.gcodes["pezzo.gcode"] = PRINT_FILE
        printer.by_hand("SDCARD_PRINT_FILE FILENAME=pezzo.gcode")
        state = window.wait_until(lambda s: s["message"], 20, "stampa fermata")
        check.contains(state["message"], "ha fermato pezzo.gcode prima di muoversi", "lo dice")
        check.contains(state["message"], "Ripristina stampa 3D", "e dice che cosa fare")
        check.equal(printer.print_state, "error", "la stampa è finita lì")
        check.equal(list(printer.real), place, "niente si è mosso")
        end = time.time() + 10
        while (printer.extruder_target or printer.bed_target) and time.time() < end:
            time.sleep(0.1)
        check.equal((printer.extruder_target, printer.bed_target), (0, 0), "ugello e piatto sono di nuovo spenti")
        window.render("stampa_3d_fermata")
        dangers = [event for event in bad_events(printer) if "HEATS" not in event and REFUSAL not in event]
        check.equal(dangers, [], "nessun altro evento pericoloso")

        # Many files heat the bed first, and the nozzle only after Home: nobody else would turn off the bed
        window.press("BtnCloseMessage")
        printer.gcodes["solo_piatto.gcode"] = b"M140 S60\nG28\nM109 S220\nG1 Z0.2 F600\n"
        printer.by_hand("SDCARD_PRINT_FILE FILENAME=solo_piatto.gcode")
        window.wait_until(lambda s: "ha fermato solo_piatto.gcode" in s["message"], 20, "anche questa fermata")
        end = time.time() + 10
        while printer.bed_target and time.time() < end:
            time.sleep(0.1)
        check.equal((printer.extruder_target, printer.bed_target), (0, 0), "il piatto è di nuovo spento")
        check.equal(list(printer.real), place, "e niente si è mosso")

        # Heaters left on by somebody: next to the pen they are not needed
        printer.by_hand("M104 S200")
        window.do("open", "CardPen", "yes")
        window.press("BtnHome")
        window.wait_until(lambda s: is_quiet(s) and s["main"] == "Registra contatto", 40, "assi azzerati")
        check.equal(printer.extruder_target, 0, "azzerando gli assi l'ugello si spegne")

        # With the printer back as it was, the same file goes on
        printer.pen_mounted = False
        restore_printing(window)
        printer.by_hand("SDCARD_PRINT_FILE FILENAME=pezzo.gcode")
        check.equal(printer.wait_job(30), "complete", "tornata alla stampa 3D, il file parte")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_home_by_others(check):
    """In plotter mode only the program homes the axes: what begins from Home on the screen of the printer stops there, even if cold."""
    star = write_drawing("stella_casa.svg", STAR_SVG)
    options = {"is_creality": True, "turns_off_motors": False}
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        get_ready(window, printer)
        start_drawing(window)
        wait_completed(window, printer, 0, 60)
        place = list(printer.real)

        def is_refused(gcode):
            try:
                printer.by_hand(gcode)
            except simulator.GCodeError as error:
                return REFUSAL in str(error)
            return False

        for gcode in ("G28", "G28 Z", "G28\nM104 S140\nBED_MESH_CALIBRATE", "BED_MESH_CLEAR\nG28 X Y Z"):
            check(is_refused(gcode), f"rifiutato: {gcode.splitlines()}")
        check.equal(list(printer.real), place, "niente si è mosso")
        check.equal(printer.extruder_target, 0, "e niente si è scaldato")

        # For the program nothing has happened: the height of the paper is still good
        time.sleep(4)
        check(window.eval("_session.Contact") not in ("null", ""), "l'altezza del foglio resta")
        ink = len(printer.ink)
        start_drawing(window)
        wait_completed(window, printer, ink, 60)
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"e si disegna ancora: {heights_of(printer)}")

        # With the motors off a leveling cannot even begin without Home
        printer.by_hand("M84")
        check(is_refused("G28\nBED_MESH_CALIBRATE"), "rifiutato anche a motori spenti")
        dangers = [event for event in bad_events(printer) if REFUSAL not in event]
        check.equal(dangers, [], "nessun evento pericoloso")


def ui_measured_bed(check):
    """The printer follows the shape of the bed it has measured, from when it is turned on and after every Home: the pen must not."""
    with open_lines("righe_piatto.svg", is_creality=True, turns_off_motors=True, measured_bed=0.4) as bench:
        window, printer = bench.window, bench.printer
        check(printer.is_following_bed, "appena accesa la segue")
        get_ready(window, printer, tip=CENTER)
        contact = window.eval("_session.Contact.OffsetZ")
        for turn in ("primo", "secondo", "terzo"):  # With the motors off in between: X and Y are homed again
            ink = len(printer.ink)
            start_drawing(window)
            wait_completed(window, printer, ink, 90)
            check(not printer.is_following_bed, f"{turn} disegno: il piatto è piano")
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"la stessa altezza su tutto il foglio: {heights_of(printer)}")
        check.equal(window.eval("_session.Contact.OffsetZ"), contact, "il contatto è sempre quello")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")

        printer.pen_mounted = False
        restore_printing(window)
        check(printer.is_following_bed, "tornata alla stampa 3D ritrova la forma del piatto")


def ui_motors_starting(check):
    """For some seconds after being turned on the printer ignores Home, and does not say it: nothing has to move."""
    refuse_to_move(check, simulator.CREALITY_SENSORLESS)


def ui_motors_starting_silently(check):
    """The same with macros that do not remember which axes are homed."""
    refuse_to_move(check, simulator.PLAIN_SENSORLESS)


def refuse_to_move(check, sensorless):
    star = write_drawing("stella_avvio.svg", STAR_SVG)
    options = {"is_creality": True, "motors_start": 9, "turns_off_motors": False, "sensorless": sensorless}
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        prepare_plotter(window)  # Klipper has just restarted
        place = printer.real[:2]
        window.do("open", "CardPen", "yes")
        window.press("BtnHome")
        state = window.wait_until(lambda s: s["message"] and is_quiet(s), 30, "Home ignorata")
        check.contains(state["message"], "non ha azzerato gli assi", "se ne accorge")
        check.contains(state["message"], "attendi", "e dice di aspettare")
        check.equal(printer.real[:2], place, "la testina non si è spostata")
        check.equal(state["main"], "Azzera assi", "il passo è ancora quello")

        time.sleep(max(0, printer.motors_ready_at - time.time()) + 0.3)
        home(window)
        touch(window, printer)
        start_drawing(window)
        wait_completed(window, printer, 0, 60)
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"altezza giusta: {heights_of(printer)}")

        # The same with the height of the paper already registered: it is not lost
        turn_motors_off(window, printer)
        printer.motors_ready_at = time.time() + 6
        window.do("open", "CardPen", "yes")
        window.press("BtnWake")
        state = window.wait_until(lambda s: s["message"] and is_quiet(s), 30, "motori non pronti")
        check.contains(state["message"], "non ha azzerato gli assi", "se ne accorge anche qui")
        check(window.eval("_session.Contact") not in ("null", ""), "l'altezza del foglio resta")
        time.sleep(max(0, printer.motors_ready_at - time.time()) + 0.3)
        ink = len(printer.ink)
        start_drawing(window)
        wait_completed(window, printer, ink, 60)
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"stessa altezza: {heights_of(printer)}")
        check.equal(homings(printer)[-1], WAKING, "azzerando solo X e Y")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_skipped_moves(check):
    """The firmware skips a move out of its limits and then counts from the wrong place: the pen must not go down for this."""
    star = write_drawing("stella_saltata.svg", STAR_SVG)
    options = {"is_creality": True, "turns_off_motors": False}
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        get_ready(window, printer)
        window.do("open", "CardPen", "yes")

        def skip(*commands):
            """Somebody asks for it from Fluidd. Klipper believes the nozzle is where it has never arrived."""
            place = list(printer.real)
            printer.by_hand("\n".join(["G91", *commands, "G90"]))
            check.equal(list(printer.real), place, "il movimento è stato saltato")
            window.wait_until(lambda s: window.eval("_session.Status.HasSkippedMove") == "True", 10, "movimento saltato")

        rest = printer.height
        skip("G1 Z400 F600")
        window.press("Abbassa la penna di 1 mm")
        window.wait_until(is_quiet, 20, "un passo in giù")
        check(abs(printer.height - (rest - 1)) < 0.02, f"scende di quanto chiesto, e non di più: da {rest} a {printer.height}")

        skip("G1 X900 Y900 F3000")
        lowest = printer.height
        window.press("BtnPark")
        window.wait_until(is_quiet, 20, "parcheggio")
        check(printer.height >= lowest, f"parcheggiando si alza soltanto: {printer.height}")
        check(abs(printer.real[0] - 10) < 0.1 and abs(printer.real[1] - 240) < 0.1, f"e arriva dove deve: {printer.real}")

        skip("G1 Z400 F600")
        start_drawing(window)
        wait_completed(window, printer, 0, 60)
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"disegna all'altezza registrata: {heights_of(printer)}")

        skip("G1 Z400 F600")
        window.do("open", "CardPen", "yes")
        window.press("BtnHome")
        window.wait_until(lambda s: is_quiet(s) and s["main"] == "Registra contatto", 40, "assi azzerati")
        check(printer.height > 5, f"azzerando la penna resta in alto: {printer.height}")
        dangers = [event for event in bad_events(printer) if "SKIPPED" not in event]
        check.equal(dangers, [], "nessun evento pericoloso")
        check.equal(len([event for event in printer.events if "SKIPPED" in event]), 4, "nessun movimento del programma è stato saltato")


def ui_nozzle_heated(check):
    """The printer pauses a drawing by itself, as its camera can do, and heats the nozzle: the program turns it off at once."""
    with open_lines("righe_ugello.svg", is_creality=True) as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        printer.speedup = 4
        start_drawing(window)
        draw_until(window, printer, 30, 4)
        printer.by_hand("PAUSE")
        state = window.wait_until(lambda s: "ha acceso l'ugello" in s["message"], 20, "ugello acceso")
        check.contains(state["message"], "telecamera", "spiega chi può essere stato")
        check.equal(printer.extruder_target, 0, "ed è già spento")
        window.render("ugello_spento")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s), 30, "ripresa")
        check.equal(printer.extruder_target, 0, "anche dopo la ripresa")
        printer.speedup = 200
        wait_completed(window, printer, 0, 90)
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"all'altezza registrata: {heights_of(printer)}")
        dangers = [event for event in bad_events(printer) if "HEATS" not in event]  # The macros of the printer do it
        check.equal(dangers, [], "nessun altro evento pericoloso")


def ui_gentle_moves(check):
    """The acceleration chosen for the pen holds for the drawing only, however it ends."""
    with open_lines("righe_dolci.svg", is_creality=True) as bench:
        window, printer = bench.window, bench.printer
        usual = printer.accel
        window.do("open", "CardAdvanced", "yes")
        check.equal(window.do("get", "TxtAcceleration"), "2000", "di serie")
        wait_drawn(window)
        before = number_of(window, "_plan.Seconds")
        window.set("TxtAcceleration", "50")
        state = window.wait_until(lambda s: s["title"] == "Correggi le impostazioni", 5, "troppo poca")
        check.contains(state["details"], "da 200 a 20000", "dice quali valori vanno bene")
        window.set("TxtAcceleration", "800")
        wait_drawn(window)
        window.wait_until(lambda s: number_of(window, "_plan.Seconds") > before + 0.3, 10, "durata aggiornata")

        get_ready(window, printer, tip=CENTER)
        printer.speedup = 4
        start_drawing(window)
        draw_until(window, printer, 20, 3)
        check.equal(printer.accel, 800, "mentre disegna")
        window.press("BtnCancel")
        wait_question(window)
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 30, "interrotto")
        check.equal(printer.accel, usual, "interrotto, torna quella della stampante")

        printer.speedup = 200
        window.do("open", "CardDraw", "yes")
        window.press("BtnOutline")
        window.wait_until(lambda s: "finito" in s["message"] and is_quiet(s), 60, "contorno")
        check.equal(printer.accel, usual, "a lavoro finito anche")

        limits = [command for command in printer.commands if command.startswith("SET_IDLE_TIMEOUT")]
        check.equal(limits, [], "i motori della i7 restano già accesi a lungo: il programma non accorcia il tempo")


def ui_first_day(check):
    """What the guide says for the first time with the real printer, step by step, on the most similar one there is."""
    star = write_drawing("stella_primo_giorno.svg", STAR_SVG)
    options = {
        "is_creality": True, "turns_off_motors": True, "motors_start": 4, "printer_cfg": LEVELING_CFG, "pen_mounted": False, "height": 40.0,
    }
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        original = dict(printer.config)
        state = look_at_printer(window)
        check.equal(state["question"], "La stampante va bene per la penna", "1. controllo")
        window.press("BtnDecline")
        check.equal(writings(printer), [], "il controllo non tocca niente")

        state = prepare_plotter(window)
        check.equal(state["mode"], "Plotter", "2. preparata")
        copy = printer.config.get("sensorless.cfg.plotter_backup")
        check.equal(copy, original["sensorless.cfg"], "la copia dell'originale è sulla stampante")

        # Without the pen: what matters is to see where everything goes
        time.sleep(max(0, printer.motors_ready_at - time.time()) + 0.3)
        lowest = printer.height
        home(window)
        check(printer.height >= lowest, f"3. senza penna: azzerando si alza soltanto, da {lowest} a {printer.height}")

        printer.pen_mounted = True
        state = touch(window, printer)
        check.contains(state["cards"]["CardPen"]["summary"], "registrat", "4. contatto")
        window.do("open", "CardDraw", "yes")
        run_job(window, printer, "BtnOutline")
        run_job(window, printer, "BtnDryRun")
        check.equal(len(printer.ink), 0, "5. contorno e prova in aria non toccano il foglio")
        run_job(window, printer, "BtnMain")
        check(len(ink_after(printer, 0)) > 5, "6. il disegno c'è")
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"all'altezza registrata: {heights_of(printer)}")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")

        printer.pen_mounted = False
        state, _ = restore_printing(window)
        check.equal(state["mode"], "Stampa 3D", "7. ripristinata")
        for name in ("sensorless.cfg", "printer.cfg"):
            check.equal(printer.config[name], original[name], f"{name} identico a prima")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
