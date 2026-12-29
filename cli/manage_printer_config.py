"""
Safe Configuration Manager for Creality SparkX i7 (Pen Plotter Mode)
- Makes Home Z (Casetta con Z) 100% safe: never pushes pen into bed with strain gauge
- Refuses 3D prints, leveling and calibrations started by mistake with the pen mounted, before anything moves
- Lets the printer work without filament (pause_on_runout off)
- Backs up the factory configs and supports instant 1-click restore
- Reports success only when Klipper confirms that it is running the new configuration

The app does the same in src/SparkXPenPlotter/Services/Printer (KlipperConfig.cs, MoonrakerClient.cs): keep them aligned.
"""

import argparse
import re
import sys
import time

from moonraker import Moonraker, PrinterError, add_connection_options

SENSORLESS_FILE = "sensorless.cfg"
PRINTER_FILE = "printer.cfg"
BACKUP_SUFFIX = ".plotter_backup"

# What the printer says to who homes it, or prints, while it is set up for the pen
PRINT_REFUSAL = "Stampante pronta per la penna: per stampare in 3D premi prima Ripristina stampa 3D in SparkX Pen Plotter Studio"

# Homes all the axes in plotter mode. PEN is the permission: nobody else writes it
PLOTTER_HOME_COMMAND = "G28 PEN1"

# Present in every plotter Home Z written so far, and in the current one only.
# They are commands, not comments, so they are also visible in the configuration Klipper is running.
PLOTTER_MARKER = "SET_KINEMATIC_POSITION Z=25.0"
CURRENT_PLOTTER_MARKER = PRINT_REFUSAL

# Never moves towards the bed. G92 clears the contact offset of the previous drawings, so the app
# can tell that the contact has to be registered again.
# 3D prints, leveling and calibrations begin from Home: they would take this height for the real one and push the pen,
# or the nozzle, into the bed. Without the permission they are stopped here, before anything moves.
# BED_MESH_CLEAR: these heights are only a convention, and must not follow the bed as the nozzle has measured it.
PLOTTER_HOME_BLOCK = """\
  {% if home_all or 'Z' in params %}
    # SAFE PLOTTER HOME Z: Prevents pen crash into bed and System Error
    {% if 'PEN' not in params %}
      {action_raise_error("Stampante pronta per la penna: per stampare in 3D premi prima Ripristina stampa 3D in SparkX Pen Plotter Studio")}
    {% endif %}
    BED_MESH_CLEAR
    SET_KINEMATIC_POSITION Z=25.0 SET_HOMED=Z
    G92 Z25.0
    G91
    G1 Z5.0 F600
    G90
    SET_GCODE_VARIABLE MACRO=xyz_ready VARIABLE=z_ready VALUE=1
  {% endif %}"""

# For a printer whose macros do not remember which axes are homed: Klipper would refuse the whole Home Z
PLAIN_PLOTTER_HOME_BLOCK = "\n".join(line for line in PLOTTER_HOME_BLOCK.split("\n") if "SET_GCODE_VARIABLE" not in line)

FACTORY_HOME_BLOCK = """\
  {% if home_all or 'Z' in params %}
    PRES_CHECK
    G4 P1000
    _HOME_Z
    BED_MESH_PROFILE LOAD="default"
  {% endif %}"""

HOME_BLOCK_START = re.compile(r"[ \t]*\{%-?\s*if home_all or 'Z' in params\s*-?%\}")
IF_TAG = re.compile(r"\{%-?\s*(if|endif)\b.*?%\}", re.DOTALL)
SENSOR_SECTION = r"^(\[filament_switch_sensor filament_sensor\][^\n]*\n(?:(?!\[)[^\n]*\n)*?[ \t]*"
PAUSE_ON_RUNOUT = re.compile(SENSOR_SECTION + r"pause_on_runout[ \t]*[:=][ \t]*)(true|false)", re.MULTILINE | re.IGNORECASE)
UPRIGHT_FILAMENT_PIN = re.compile(
    SENSOR_SECTION + r"switch_pin[ \t]*[:=][ \t]*)nozzle_mcu:PA1(?!\d)", re.MULTILINE | re.IGNORECASE)

# The comment left beside the option tells that it has been turned off from here
LEVELING_OFF = "false # true without the pen"
FORCED_LEVELING = re.compile(
    r"^(\[virtual_sdcard\][^\n]*\n(?:(?!\[)[^\n]*\n)*?[ \t]*forced_leveling[ \t]*[:=][ \t]*)(?:true|yes|on|1)(?![\w.])",
    re.MULTILINE | re.IGNORECASE)

# --- Text of the configuration files ---

def is_on(value):
    return str(value).strip().lower() in ("true", "1", "yes", "on")

def is_plotter_config(config):
    """With the bed felt before every file the pen is not protected yet, even if Home Z is the right one."""
    return CURRENT_PLOTTER_MARKER in str(config) and not is_on(config.get("virtual_sdcard", {}).get("forced_leveling"))

def is_printing_config(config):
    """A customized Home Z cannot be recognised once it is back: what matters is that the one of the pen is gone."""
    return PLOTTER_MARKER not in str(config)

def find_home_block(sensorless):
    """Returns the text of the Home Z block, or None when the file does not contain it."""
    start = HOME_BLOCK_START.search(sensorless or "")
    if not start:
        return None

    # The block ends at its own endif, not at the one of a nested if
    depth = 1
    for tag in IF_TAG.finditer(sensorless, start.end()):
        depth += 1 if tag.group(1) == "if" else -1
        if depth == 0:
            return sensorless[start.start():tag.end()]
    return None

def set_pause_on_runout(printer_cfg, value):
    """Changes only pause_on_runout of the filament sensor; everything else is left as it is."""
    return PAUSE_ON_RUNOUT.sub(rf"\g<1>{value}", printer_cfg, count=1)

def restore_filament_sensor(printer_cfg, original):
    """
    The filament sensor as it was before the plotter: it pauses the prints, unless in the copy of the original file it did not.
    Also undoes the inverted pin written by the first versions of this script.
    """
    option = PAUSE_ON_RUNOUT.search(original or "")
    if not UPRIGHT_FILAMENT_PIN.search(original or ""):
        printer_cfg = UPRIGHT_FILAMENT_PIN.sub(r"\g<1>!nozzle_mcu:PA1", printer_cfg, count=1)
    return set_pause_on_runout(printer_cfg, option.group(2).lower() if option else "true")

def stop_forced_leveling(printer_cfg):
    """Some printers of Creality feel the whole bed with the nozzle before the first file they execute after being turned on."""
    return FORCED_LEVELING.sub(rf"\g<1>{LEVELING_OFF}", printer_cfg, count=1)

def restore_forced_leveling(printer_cfg):
    """Only if it has been turned off from here."""
    return printer_cfg.replace(LEVELING_OFF, "true")

# --- Files on the printer ---
# They are handled as Latin-1: every byte is preserved, whatever their encoding is

def read_config(printer, filename):
    """Returns None only when the file does not exist: any other failure is an exception."""
    try:
        return printer.download(f"/server/files/config/{filename}").decode("latin-1")
    except PrinterError as error:
        if error.status == 404:
            return None
        raise

def write_config(printer, filename, content):
    """Writes the file and reads it back: Klipper would not start with an incomplete one."""
    try:
        printer.upload(filename, content.encode("latin-1"), root="config")
    except PrinterError as error:
        raise PrinterError(f"{filename} was not saved: {error}") from error
    if read_config(printer, filename) != content:
        raise PrinterError(f"{filename} was not saved completely: repeat this command before restarting the printer")
    print(f"   -> {filename} saved")

def update_config(printer, filename, current, updated):
    """Returns whether there was something to change."""
    if updated == current:
        return False
    write_config(printer, filename, updated)
    return True

# --- Change of mode ---

def check_printer_is_free(printer):
    """The mode can be changed only when idle, or when Klipper is stopped by an error to be repaired."""
    if printer.get("/server/info")["klippy_state"] == "ready":
        job = printer.find_running_job()
        if job:
            raise PrinterError(f"the printer is busy ({job}): wait for the end of the job or cancel it")

def read_running_config(printer):
    """The configuration Klipper has loaded, as sections and options. None when it is stopped."""
    try:
        return printer.get("/printer/objects/query?configfile=config")["status"]["configfile"]["config"]
    except (PrinterError, LookupError):
        return None

def is_mode_running(printer, is_expected_config):
    """
    True when Klipper works and has loaded the configuration of this mode. The saved files are not enough:
    Klipper reads them only when it starts, and it also shows a configuration that it has refused.
    """
    try:
        if printer.get("/server/info")["klippy_state"] != "ready":
            return False
    except (PrinterError, LookupError):
        return False
    config = read_running_config(printer)
    return config is not None and is_expected_config(config)

def activate_config(printer, changed, is_expected_config, mode_name):
    """Restarts Klipper and waits until it runs the requested mode: only then the change is done."""
    if not changed and is_mode_running(printer, is_expected_config):
        print(f"\nThe printer is already in {mode_name} mode.")
        return

    print("Restarting Klipper...")
    try:
        printer.run_gcode("FIRMWARE_RESTART")
    except PrinterError:
        pass  # Klipper drops the connection while it restarts: this says nothing about the outcome

    deadline = time.monotonic() + 45
    while time.monotonic() < deadline:
        time.sleep(1.5)
        if is_mode_running(printer, is_expected_config):
            print(f"\nSUCCESS: {mode_name} mode is active on the printer.")
            return

    raise PrinterError(
        f"the files of {mode_name} mode have been saved, but the printer does not confirm that it is using them.\n"
        "DO NOT run Home Z: restart the printer (if its screen shows 'restart', touch it) and repeat this command.")

def enable_plotter_mode(printer):
    check_printer_is_free(printer)

    # Without this command the pen cannot be protected. When Klipper is stopped nobody can tell: writing its files can repair it
    running = read_running_config(printer)
    if running is not None and not is_on(running.get("force_move", {}).get("enable_force_move")):
        raise PrinterError("this printer does not allow SET_KINEMATIC_POSITION (enable_force_move): it has not been changed")

    sensorless = read_config(printer, SENSORLESS_FILE)
    home_block = find_home_block(sensorless)
    if home_block is None:
        raise PrinterError(f"Home Z block not found in {SENSORLESS_FILE}: the printer has not been changed")
    printer_cfg = read_config(printer, PRINTER_FILE)

    print("Backing up the factory configs...")
    # A file already in plotter mode must never become the backup
    if PLOTTER_MARKER not in home_block:
        write_config(printer, SENSORLESS_FILE + BACKUP_SUFFIX, sensorless)
    if printer_cfg is not None and read_config(printer, PRINTER_FILE + BACKUP_SUFFIX) is None:
        write_config(printer, PRINTER_FILE + BACKUP_SUFFIX, printer_cfg)

    print("Securing Home Z and disabling the pause without filament...")
    has_axis_flag = "variable_z_ready" in (str(running) if running is not None else sensorless)
    plotter_block = PLOTTER_HOME_BLOCK if has_axis_flag else PLAIN_PLOTTER_HOME_BLOCK
    changed = update_config(printer, SENSORLESS_FILE, sensorless, sensorless.replace(home_block, plotter_block, 1))
    if printer_cfg is not None:
        changed |= update_config(
            printer, PRINTER_FILE, printer_cfg, stop_forced_leveling(set_pause_on_runout(printer_cfg, "false")))

    activate_config(printer, changed, is_plotter_config, "Pen Plotter")

def restore_factory_mode(printer):
    check_printer_is_free(printer)

    # Older versions could save a file already in plotter mode as backup: that one is not usable
    backup = read_config(printer, SENSORLESS_FILE + BACKUP_SUFFIX)
    factory_block = find_home_block(backup)
    if factory_block is not None and PLOTTER_MARKER in factory_block:
        factory_block = None

    # Put back only the Home Z block: the rest of the file may have been changed in the meantime
    sensorless = read_config(printer, SENSORLESS_FILE)
    home_block = find_home_block(sensorless)
    if home_block is None and factory_block is None:
        raise PrinterError(f"Home Z block not found in {SENSORLESS_FILE} and no usable factory backup: "
                           "the printer has not been changed")
    if home_block is None:
        restored = backup
    elif PLOTTER_MARKER in home_block:
        restored = sensorless.replace(home_block, factory_block or FACTORY_HOME_BLOCK, 1)
    else:
        restored = sensorless

    print("Restoring the factory Home Z and the filament sensor...")
    changed = update_config(printer, SENSORLESS_FILE, sensorless, restored)

    printer_cfg = read_config(printer, PRINTER_FILE)
    if printer_cfg is not None:
        original = read_config(printer, PRINTER_FILE + BACKUP_SUFFIX)
        changed |= update_config(
            printer, PRINTER_FILE, printer_cfg, restore_forced_leveling(restore_filament_sensor(printer_cfg, original)))

    activate_config(printer, changed, is_printing_config, "3D printing")

def main():
    parser = argparse.ArgumentParser(description="Prepares the printer for the pen plotter, or restores 3D printing mode")
    parser.add_argument("--restore", action="store_true", help="Restore the factory 3D printing mode")
    add_connection_options(parser)
    args = parser.parse_args()

    printer = Moonraker(args.host, args.port)
    if args.restore:
        restore_factory_mode(printer)
        print("Remove the pen before running Home Z: the nozzle touches the bed again.")
    else:
        enable_plotter_mode(printer)
        print(f"Home the axes with the application, or with {PLOTTER_HOME_COMMAND} in the console of Fluidd: any other Home is refused.")

if __name__ == "__main__":
    try:
        main()
    except PrinterError as error:
        sys.exit(f"ERROR: {error}")
