"""Scenarios of what must never stop the user: a start with bad settings, an error nobody expected. And of the short lifts."""

import json
import time

from laboratory import bad_events, get_ready, lab_window, start_drawing, WindowDriver
from scenarios_basic import ink_of_job, number_of, open_and_wait, STAR_SVG, wait_drawn, write_drawing
from scenarios_resume import Bench, CENTER, check_health, wait_completed


def dashes_svg(columns=20, rows=21, length=5, gap=3, pitch=5):
    """Many short lines, one near the other. At 100% a unit is a millimeter: it is as large as what the usual sheet can hold."""
    lines = "".join(
        f"M{4 + column * (length + gap)} {8 + row * pitch}h{length}"
        for row in range(rows) for column in range(columns))
    corners = "M0 0h0.5M169.5 120h0.5"
    return (
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 170 120">'
        f'<path fill="none" stroke="#000" d="{lines}{corners}"/></svg>')


def error_log(window):
    path = window.settings_file.parent / "errors.log"
    return path.read_text(encoding="utf-8") if path.exists() else ""


def ui_startup_failure(check):
    """The settings saved make the window fail: the program opens all the same, and nothing of them is lost."""
    saved = {"PrinterAddress": "guasto", "Settings": {"DrawSpeed": 2222}}
    window = WindowDriver(preferences=saved)
    try:
        state = window.wait_until(lambda s: s["main"] != "", 20, "la finestra si apre lo stesso")
        log = window.log()
        check(log.count("box [") == 1, f"un solo avviso: {log}")
        check.contains(log, "si riparte da quelle iniziali", "l'avviso dice che cosa succede")
        window.do("open", "CardAdvanced", "yes")
        check.equal(window.do("get", "TxtDrawSpeed"), "1500", "impostazioni iniziali")

        aside = [path for path in window.settings_file.parent.glob("settings_*.json")]
        check.equal(len(aside), 1, "le impostazioni di prima sono messe da parte")
        check.equal(json.loads(aside[0].read_text(encoding="utf-8")), saved, "e sono quelle")
        check.contains(log, aside[0].name, "l'avviso dice dove sono")
        check.contains(error_log(window), "guasto di prova all'apertura", "il registro degli errori dice perché")
        check.contains(error_log(window), "MainWindow", "e dove")

        window.set("TxtDrawSpeed", "1800")
        check(state is not None, "la finestra risponde")
        window.do("close")
        check(window.process.wait(10) is not None, "chiusa la finestra il programma finisce")
        again = WindowDriver(data_folder=window.data)
        try:
            again.wait_until(lambda s: s["main"] != "", 20, "riaperto")
            again.do("open", "CardAdvanced", "yes")
            check.equal(again.do("get", "TxtDrawSpeed"), "1800", "le nuove impostazioni si ritrovano")
            check.equal(again.log().count("box"), 0, "nessun avviso la volta dopo")
        finally:
            again.close()
    finally:
        window.close()


def ui_unexpected_errors(check):
    """An error that comes back does not cover the window with messages, and is written down once."""
    with lab_window() as (window, printer, server):
        for _ in range(4):
            window.do("fail", "errore di prova 1")
            time.sleep(0.2)
        log = window.log()
        check.equal(log.count("Errore imprevisto"), 1, "un errore che si ripete si mostra una volta")
        check.contains(log, "errors.log", "il messaggio dice dove sono i particolari")
        window.do("fail", "errore di prova 2")
        time.sleep(0.2)
        check.equal(window.log().count("Errore imprevisto"), 1, "un altro errore si mostra")
        written = error_log(window)
        check.equal(written.count("errore di prova 1"), 1, "nel registro una volta sola")
        check.equal(written.count("errore di prova 2"), 1, "e anche il secondo")
        check.contains(written, "versione 1.", "con la versione del programma")
        check.equal(window.state()["link"], "Ready", "la finestra continua a lavorare")


def ui_every_tip(check):
    """Whatever has been chosen, the window opens again: the lines on the preview are as thick as the tip."""
    star = write_drawing("punte.svg", STAR_SVG)
    for tip in ("Marker", "Fine", "Detailed"):
        for theme in ("Light", "Dark"):
            window = WindowDriver(preferences={"LastFile": str(star), "Options": {"Tip": tip}, "Theme": theme})
            try:
                state = window.wait_until(lambda s: "tratt" in s["info"], 20, f"{tip} {theme}")
                check.contains(state["cards"]["CardDrawing"]["summary"], "punte.svg", f"{tip} {theme}: il disegno c'è")
                check.equal(window.log().count("box"), 0, f"{tip} {theme}: nessun messaggio")
                check.equal(error_log(window), "", f"{tip} {theme}: nessun errore")
            finally:
                window.close()


def ui_short_lifts(check):
    """With the short lifts a drawing made of dashes takes less, and the pen leaves nothing between them."""
    dashes = write_drawing("trattini.svg", dashes_svg())
    star = write_drawing("tratti_lunghi.svg", STAR_SVG)
    with Bench() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        window.do("open", "CardAdvanced", "yes")
        open_and_wait(window, star)
        check.equal(window.do("get", "TxtShortLifts"), "Con questo disegno la durata non cambia.", "un tratto solo")

        open_and_wait(window, dashes)
        check.equal(window.do("get", "ChkShortLifts"), "False", "di serie sono spente")
        check.equal(
            window.do("get", "TxtShortLifts"), "Con questo disegno farebbero risparmiare circa 2 min.", "quanto varrebbero")
        before = number_of(window, "_plan.Seconds")
        saving = number_of(window, "_plan.ShortLiftSeconds")
        window.press("ChkShortLifts")
        wait_drawn(window)
        after = number_of(window, "_plan.Seconds")
        check(abs(before - after - saving) < 0.5, f"la durata cala di quanto detto: {before:.0f} - {after:.0f} = {saving:.0f}")
        check.equal(window.do("get", "TxtShortLifts"), "Con questo disegno fanno risparmiare circa 2 min.", "quanto valgono")
        check.equal(window.do("texts"), "", "nessun testo tagliato")
        window.render("alzate_corte")

        start = len(printer.ink)
        start_drawing(window)
        wait_completed(window, printer, start, timeout=90)
        gcode = printer.gcodes["plotter_draw.gcode"].decode()
        check(gcode.count("G1 Z6.00 F800") > 400, f"alzate di 1 mm: {gcode.count('G1 Z6.00 F800')}")
        lines = [
            (begin, end) for begin, end, height, is_job in printer.ink
            if is_job and abs(begin[0] - end[0]) + abs(begin[1] - end[1]) > 0.01]
        total = sum(abs(begin[0] - end[0]) + abs(begin[1] - end[1]) for begin, end in lines)
        check(abs(total - 420 * 5 - 1) < 5, f"sul foglio ci sono solo i trattini: {total:.1f} mm")
        check(all(abs(begin[1] - end[1]) < 0.02 for begin, end in lines), "niente fra una riga e l'altra")
        check(len(ink_of_job(printer)) > 0, "il disegno è sul foglio")
        check_health(check, bench, window)

        window.do("close")
        time.sleep(1)
        saved = json.loads(window.settings_file.read_text(encoding="utf-8"))
        check.equal(saved["Settings"]["HasShortLifts"], True, "la scelta è ricordata")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
