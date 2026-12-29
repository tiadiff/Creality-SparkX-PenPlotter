"""Makes the manual in PDF and the picture with the parts of the program, from the pages in docs/source.

    python tools/make_manual.py

Needs Microsoft Edge, which comes with Windows, and nothing else. The pictures of the window are made by make_screenshots.py.
"""

import os
import shutil
import subprocess
import sys
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parents[1]
DOCS = REPOSITORY / "docs"
SOURCE = DOCS / "source"
PROFILE = REPOSITORY / "obj" / "edge"  # Never the one of the user


def find_edge():
    for variable in ("ProgramFiles(x86)", "ProgramFiles"):
        path = Path(os.environ.get(variable, "")) / "Microsoft" / "Edge" / "Application" / "msedge.exe"
        if path.exists():
            return path
    raise SystemExit("Microsoft Edge not found")


def run_edge(page, *options):
    subprocess.run(
        [
            str(find_edge()), "--headless=new", "--disable-gpu", "--no-first-run", f"--user-data-dir={PROFILE}", *options,
            (SOURCE / page).as_uri(),
        ],
        check=True, timeout=120, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def make(target, page, *options):
    before = target.stat().st_mtime_ns if target.exists() else None
    target.parent.mkdir(parents=True, exist_ok=True)
    run_edge(page, *options)
    if not target.exists() or target.stat().st_mtime_ns == before:
        raise SystemExit(f"{target} has not been written: is it open in another program?")
    print(target, target.stat().st_size // 1024, "kB")


def main():
    try:
        picture = DOCS / "images" / "architecture.png"
        make(picture, "architecture.html", "--hide-scrollbars", "--force-device-scale-factor=1.5", "--window-size=1600,776",
             f"--screenshot={picture}")
        manual = DOCS / "Guida_utente.pdf"
        make(manual, "guida_utente.html", "--no-pdf-header-footer", f"--print-to-pdf={manual}")
    finally:
        shutil.rmtree(PROFILE, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
