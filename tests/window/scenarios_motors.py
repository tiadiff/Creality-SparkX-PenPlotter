"""Scenarios of a printer that turns the motors off, as the SparkX i7 does at the end of every job: the height of the paper
registered once stays good, and only X and Y are homed again."""

import re
import time

import simulator
from laboratory import bad_events, get_ready, is_quiet, lab_window, start_drawing, touch
from scenarios_basic import (
    COLORS_SVG, ink_after, STAR_SVG, swap_pen, wait_drawn, wait_question, wait_ready_bar, write_drawing,
)
from scenarios_resume import (
    CENTER, check_health, count_missing, draw_until, find_place, FRAME, LINES, open_lines, points_along, wait_completed,
)

SLEEPING = "Motori spenti, altezza ricordata"
WAKING = "G28 X Y"


def wait_asleep(window, timeout=20):
    return window.wait_until(
        lambda s: is_quiet(s) and s["cards"]["CardPen"]["summary"] == SLEEPING, timeout, "motori spenti")


def turn_motors_off(window, printer):
    printer.by_hand("M84")
    return wait_asleep(window)


def wait_awake(window, timeout=30):
    return window.wait_until(
        lambda s: is_quiet(s) and window.do("visible", "BtnPark") == "True", timeout, "motori accesi")


def homings(printer, start=0):
    """The commands that home the axes, after a certain moment."""
    return [command for command in list(printer.commands)[start:] if command.startswith("G28")]


def count_jobs(printer):
    return sum("SDCARD_PRINT_FILE" in command for command in list(printer.commands))


def run_job(window, printer, button):
    """Starts a job and waits until the motors are turned off at its end. Gives the question asked, if any."""
    jobs = count_jobs(printer)
    question = ""
    window.press(button)
    end = time.time() + 60
    while count_jobs(printer) == jobs:
        state = window.state()
        if state["question"]:
            question = state["questionText"]
            window.press("BtnConfirm")
        if time.time() > end:
            raise TimeoutError(f"{button}: il lavoro non parte: {state}")
        time.sleep(0.05)
    printer.wait_job(60)
    wait_asleep(window)
    return question


def heights_of(printer, start=0):
    return sorted({round(height, 2) for _, _, height, is_job in printer.ink[start:] if is_job})


def ui_motors_off_after_jobs(check):
    """The height registered once is good for an outline, a dry run and two drawings."""
    star = write_drawing("stella_motori.svg", STAR_SVG)
    options = {"turns_off_motors": True}
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        get_ready(window, printer)
        window.do("open", "CardDraw", "yes")
        check.equal(run_job(window, printer, "BtnOutline"), "", "il contorno parte senza domande")
        check.equal(printer.homed, "", "a lavoro finito la stampante ha spento i motori")

        state = window.state()
        check.equal(state["title"], "Tutto pronto", "si può disegnare subito")
        check.contains(state["details"], "azzera X e Y da sola", "la guida spiega che cosa farà la stampante")
        check.equal(state["main"], "Disegna su carta", "non c'è nessun passo da rifare")
        window.do("open", "CardPen", "yes")
        check.equal(window.do("visible", "BtnWake"), "True", "si possono riaccendere i motori")
        check.equal(window.do("visible", "BtnPark"), "False", "al posto del parcheggio")
        check.equal(window.do("enabled", "JogPanel"), "False", "le frecce aspettano i motori")
        check.contains(window.do("get", "TxtPenPosition"), "Riaccendi motori", "e dicono che cosa premere")
        window.render("motori_spenti")

        done = len(printer.commands)
        check.equal(run_job(window, printer, "BtnDryRun"), "", "la prova in aria parte senza domande")
        check.equal(homings(printer, done), [WAKING], "si azzerano solo X e Y")
        check.equal(len(printer.ink), 0, "finora niente inchiostro")

        question = run_job(window, printer, "BtnMain")
        check.contains(question, "ha spento i motori", "prima di usare la carta lo dice")
        first = ink_after(printer, 0)
        check(len(first) > 5, f"il disegno c'è: {len(first)} linee")
        check(all(abs(height) < 0.02 for height in heights_of(printer)), f"all'altezza registrata: {heights_of(printer)}")

        start = len(printer.ink)
        question = run_job(window, printer, "BtnMain")
        check.contains(question, "già sul foglio", "il secondo disegno è sullo stesso foglio")
        check.equal(ink_after(printer, start), first, "le linee cadono sulle stesse")
        check.equal(set(homings(printer)[1:]), {WAKING}, "Z si azzera una volta sola")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_motors_off_tools(check):
    """What can be done with the pen while the motors are off."""
    star = write_drawing("stella_motori_2.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        window.do("open", "CardPen", "yes")
        turn_motors_off(window, printer)

        rest = printer.height
        window.press("BtnHeavier")
        window.wait_until(is_quiet, 20, "pressione regolata")
        check.equal(window.do("get", "TxtAdjustment"), "0,05 mm più in basso", "la pressione si regola anche così")
        check.equal(printer.height, rest, "ma la penna non si muove")
        wait_asleep(window)

        window.press("BtnWake")
        wait_awake(window)
        window.wait_until(lambda s: "Motori accesi" in s["message"], 5, "lo conferma")
        check.equal(printer.homed, "xyz", "tutti gli assi sono di nuovo azzerati")
        shown = re.search(r"punta a ([\d,]+) mm", window.do("get", "TxtPenPosition"))
        height = float(shown.group(1).replace(",", ".")) if shown else -1
        check(abs(height - printer.height - 0.05) < 0.06, f"l'altezza scritta è quella vera: {height} e {printer.height}")

        turn_motors_off(window, printer)
        start = len(printer.ink)
        window.press("BtnTryPen")
        state = wait_question(window)
        check.contains(state["questionText"], "ha spento i motori", "la prova della penna usa la carta: chiede")
        window.press("BtnConfirm")
        window.wait_until(lambda s: is_quiet(s) and "lineetta" in s["message"], 30, "penna provata")
        line = printer.ink[start:]
        check(bool(line) and abs(line[0][2] + 0.05) < 0.02, f"la lineetta è all'altezza corretta: {line[:1]}")
        check.equal(bad_events(printer), ["DRAGGED: penna trascinata sul foglio fuori dal disegno"], "e ha toccato solo lì")
        printer.events.clear()

        # The motors can go off with the pen on the paper: it has to be lifted before anything else
        for _ in range(30):
            if printer.height < 0.01:
                break
            before = printer.height
            window.press("Abbassa la penna di 1 mm" if before < 10.5 else "Abbassa la penna di 10 mm")
            window.wait_until(is_quiet, 20, "passo")
        check(abs(printer.height + 0.05) < 0.02, f"la penna si ferma all'altezza del foglio: {printer.height}")
        turn_motors_off(window, printer)
        window.press("BtnWake")
        wait_awake(window)
        check(printer.height > 5, f"la penna è sollevata: {printer.height}")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_motors_off_colors(check):
    """Another pen for the next color: the steps are the same as with the motors on."""
    path = write_drawing("colori_motori.svg", COLORS_SVG)
    options = {"turns_off_motors": True}
    with lab_window({"LastFile": str(path)}, speedup=200, printer_options=options) as (window, printer, server):
        wait_drawn(window)
        window.do("open", "CardDrawing", "yes")
        window.do("combo", "CmbColor", "Giallo")
        wait_drawn(window)
        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        wait_ready_bar(window, "Cambia penna", 60)
        window.wait_until(lambda s: window.do("visible", "BtnWake") == "True", 20, "motori spenti")

        done = len(printer.commands)
        window.press("BtnMain")
        state = wait_question(window, 30)
        check.equal(state["question"], "Monta la penna: rosso", "chiede di montare il rosso")
        check.equal(homings(printer, done), [WAKING], "prima ha riacceso i motori")
        check(printer.height > 15, f"la penna è lontana dal foglio: {printer.height}")
        printer.by_hand("M84")  # They go off again while the pen is being changed
        swap_pen(printer, longer=2)
        window.press("BtnConfirm")
        wait_ready_bar(window, "Registra contatto", 40)
        check.equal(window.eval("_session.Contact"), "null", "il contatto della penna di prima non vale più")
        touch(window, printer, place="RdoTouchAnywhere")
        wait_ready_bar(window, "Disegna su carta")
        start = len(printer.ink)
        start_drawing(window)
        wait_ready_bar(window, "Cambia penna", 60)
        check(all(abs(height) < 0.02 for height in heights_of(printer, start)), f"altezza: {heights_of(printer, start)}")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_motors_off_in_pause(check):
    """A long pause turns the motors off: the drawing goes on from where it was."""
    with open_lines("righe_pausa.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        printer.speedup = 4
        start_drawing(window)
        draw_until(window, printer, 15, 4)
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and is_quiet(s), 20, "pausa")
        turn_motors_off(window, printer)
        check.equal(window.state()["title"], "Disegno in pausa", "resta in pausa")

        ink = len(printer.ink)
        window.press("BtnPause")
        state = wait_question(window)
        check.contains(state["questionText"], "ha spento i motori", "prima di riprendere chiede")
        window.render("ripresa_a_motori_spenti")
        window.press("BtnDecline")
        time.sleep(0.5)
        check.equal((window.state()["run"], len(printer.ink)), ("Paused", ink), "senza conferma non si muove")

        # The pressure changed in the meantime holds
        window.press("BtnJobHeavier")
        window.wait_until(is_quiet, 20, "pressione regolata in pausa")
        window.press("BtnPause")
        wait_question(window)
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s), 30, "ripresa")
        check.equal(homings(printer)[-1], WAKING, "azzera solo X e Y")
        draw_until(window, printer, 40, 4)

        # The same, with the pause asked from the screen of the printer
        printer.by_hand("PAUSE")
        window.wait_until(lambda s: s["run"] == "Paused" and is_quiet(s), 20, "pausa dallo schermo")
        turn_motors_off(window, printer)
        window.press("BtnPause")
        wait_question(window)
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s), 30, "seconda ripresa")
        printer.speedup = 200
        wait_completed(window, printer, ink)
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check(all(abs(height + 0.05) < 0.02 for height in heights_of(printer, ink)), f"altezza: {heights_of(printer, ink)}")
        dangers = [event for event in bad_events(printer) if "HEATS" not in event]  # The macros of the printer do it
        check.equal(dangers, [], "nessun evento pericoloso")


def ui_motors_off_interrupted(check):
    """The drawing is interrupted, the motors go off, the program is closed: it can still be finished."""
    with open_lines("righe_motori.svg", turns_off_motors=True) as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        printer.speedup = 4
        start_drawing(window)
        draw_until(window, printer, 30, 4)
        window.press("BtnCancel")
        wait_question(window)
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 30, "interrotto")
        wait_asleep(window)
        check(printer.height > 5, f"la penna è sollevata: {printer.height}")
        ink = len(printer.ink)
        bench.leave()

        window = bench.open()
        state = window.wait_until(lambda s: is_quiet(s) and s["main"] == "Disegna su carta", 30, "riaperto")
        check.equal(state["title"], "Disegno interrotto", "ricorda che è rimasto a metà")
        check.equal(state["cards"]["CardPen"]["summary"], "Contatto da controllare", "e che il contatto è di prima")
        window.do("open", "CardDraw", "yes")
        printer.speedup = 200
        question = run_job(window, printer, "BtnResumeDrawing")
        check.contains(question, "è stato registrato", "chiede se il contatto è ancora giusto")
        check(len(printer.ink) > ink, "ha ripreso a disegnare")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check.equal(set(homings(printer)[1:]), {WAKING}, "Z si azzera una volta sola")
        check_health(check, bench, window)


def ui_motors_off_lost(check):
    """What can really have changed the height makes the contact be asked again."""
    star = write_drawing("stella_motori_3.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}, speedup=200) as (window, printer, server):
        get_ready(window, printer)
        turn_motors_off(window, printer)
        printer.by_hand("G28 PEN1")
        state = window.wait_until(lambda s: s["main"] == "Registra contatto", 20, "azzerata da Fluidd")
        check.contains(state["message"], "è stata azzerata o riavviata", "dice perché")

        get_ready(window, printer)
        turn_motors_off(window, printer)
        printer.restart()
        state = window.wait_until(lambda s: s["main"] == "Azzera assi", 40, "riavviata")
        check.contains(state["message"], "non ricorda più l'altezza", "avvisa anche dopo un riavvio")

        # A configuration that gives a height to the pen every time the axes are homed
        get_ready(window, printer)
        turn_motors_off(window, printer)
        printer.running_config["homing_override"]["set_position_z"] = "0"
        jobs = count_jobs(printer)
        window.do("open", "CardDraw", "yes")
        window.press("BtnDryRun")
        state = window.wait_until(lambda s: is_quiet(s) and s["main"] == "Registra contatto", 40, "altezza cambiata")
        check.contains(state["message"], "non ha confermato l'altezza", "spiega che cosa è andato storto")
        check.equal(count_jobs(printer), jobs, "nessun lavoro è partito")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def ui_motors_off_custom(check):
    """With a customized configuration nobody knows what homing X and Y does to the pen: as before, it starts again."""
    custom = simulator.SENSORLESS.replace("PRES_CHECK", "G4 P10").replace("    _HOME_Z\n", "    SET_KINEMATIC_POSITION Z=20\n")
    star = write_drawing("stella_motori_4.svg", STAR_SVG)
    options = {"sensorless": custom}
    with lab_window({"LastFile": str(star)}, speedup=200, printer_options=options) as (window, printer, server):
        window.do("open", "CardPrinter", "yes")
        window.wait_until(lambda s: "BtnAcceptMode" in s["usable"], 20, "configurazione personalizzata")
        window.press("BtnAcceptMode")
        window.wait_until(lambda s: "dallo schermo" in s["title"], 20, "accettata")
        printer.by_hand("G28")
        window.wait_until(lambda s: s["main"] == "Registra contatto", 20, "azzerata dallo schermo")
        touch(window, printer)
        printer.by_hand("M84")
        state = window.wait_until(lambda s: "dallo schermo" in s["title"], 20, "motori spenti")
        check.contains(state["message"], "ha spento i motori", "dice perché il contatto non vale più")
        check.equal(window.eval("_session.Contact"), "null", "il contatto è da rifare")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
