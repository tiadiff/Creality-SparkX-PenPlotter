"""
Sends to the printer the G-code files made by process_image_to_gcode.py, and starts one of them.
"""

import argparse
import sys
from pathlib import Path

from moonraker import Moonraker, PrinterError, add_connection_options

OUTPUT_FOLDER = Path(__file__).resolve().parent / "output"

def upload_gcode(printer, path):
    printer.upload(path.name, path.read_bytes())
    print(f"Successfully uploaded {path.name} to {printer.host}")

def check_printer_is_ready(printer):
    job = printer.find_running_job()
    if job:
        raise PrinterError(f"the printer is busy ({job}): wait for the end of the job or cancel it")
    if not set("xyz") <= set(printer.read_object("toolhead").get("homed_axes", "")):
        raise PrinterError("the axes are not homed: run Home X, Y and Z, then lower the pen onto the paper")

def confirm_contact():
    """The file takes the position of the pen as contact with the paper: only the user can see if it is."""
    print("\nThe tip of the pen must be touching the paper every time a file is started.")
    print("Every job (dry-run included) leaves the pen high: lower it again before starting the next one.")
    try:
        answer = input("Is the tip touching the paper now? [y/N] ")
    except EOFError:
        answer = ""
    return answer.strip().lower() in ("y", "yes", "s", "si", "sì")

def main():
    parser = argparse.ArgumentParser(description="Sends the G-code files made by process_image_to_gcode.py to the printer")
    parser.add_argument("action", choices=["dryrun", "draw", "upload_only"],
                        help="Start the test in air, start the real drawing, or upload both files without starting")
    parser.add_argument("--name", default="3130_hornet", help="Beginning of the names of the files (default: 3130_hornet)")
    parser.add_argument("--folder", type=Path, default=OUTPUT_FOLDER, help="Folder of the files (default: cli/output)")
    parser.add_argument("--yes", action="store_true", help="Start without asking if the tip is touching the paper")
    add_connection_options(parser)
    args = parser.parse_args()

    kinds = ["dryrun", "draw"] if args.action == "upload_only" else [args.action]
    files = [args.folder / f"{args.name}_{kind}.gcode" for kind in kinds]
    for path in files:
        if not path.exists():
            sys.exit(f"ERROR: {path} not found. Run process_image_to_gcode.py to create it.")

    printer = Moonraker(args.host, args.port)
    is_start = args.action != "upload_only"
    if is_start:
        check_printer_is_ready(printer)
        if not args.yes and not confirm_contact():
            sys.exit("Not started: lower the pen onto the paper and try again.")

    for path in files:
        upload_gcode(printer, path)
    if is_start:
        # The job begins only when the whole file is on the printer
        printer.post("/printer/print/start", {"filename": files[0].name})
        print("Print job started on printer!")

if __name__ == "__main__":
    try:
        main()
    except (PrinterError, OSError) as error:
        sys.exit(f"ERROR: {error}")
