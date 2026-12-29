"""Builds the program and puts it in a zip, ready to be published.

    python tools/make_release.py                    bin/Release/v1.3.0.zip, with the version written in the project
    python tools/make_release.py --tests            the unit tests first: nothing is made if one of them fails
    python tools/make_release.py --output FOLDER    the zip goes there

A zip that is already there is not replaced. Nothing is published, and git is not touched.
Then `python tests/run_tests.py package` tries the program inside the zip, against the simulated printer.
"""

import argparse
import hashlib
import re
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parents[1]
PROJECT = REPOSITORY / "src" / "SparkXPenPlotter" / "SparkXPenPlotter.csproj"
TESTS = REPOSITORY / "tests" / "unit" / "SparkXPenPlotter.Tests.csproj"
BUILT = REPOSITORY / "obj" / "release"

# What goes with the program, besides what the project copies beside it
OTHERS = (
    "LICENSE", "CHANGELOG.md", "hardware/README.md", "hardware/portapenna.png", "hardware/vassoio.png", "hardware/Tavole_portapenna.pdf",
    "hardware/stl/*.stl",
)
NEEDED = (
    "SparkXPenPlotter.exe", "SparkXPenPlotter.dll", "LICENSE", "docs/Guida_utente.pdf", "samples/barca.svg", "hardware/stl/base_frontale.stl",
)


def run(*command):
    """Stops at the first problem, with what the command has written."""
    done = subprocess.run(command, cwd=REPOSITORY, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if done.returncode != 0:
        raise SystemExit(f"{' '.join(map(str, command))}\n{done.stdout[-3000:]}{done.stderr[-1000:]}")
    return done.stdout


def find_version():
    return re.search(r"<Version>([^<]+)</Version>", PROJECT.read_text(encoding="utf-8")).group(1)


def collect():
    """The files of the zip: the name each one has inside it, and where it is now."""
    files = {path.relative_to(BUILT).as_posix(): path for path in BUILT.rglob("*") if path.is_file()}
    for pattern in OTHERS:
        for path in REPOSITORY.glob(pattern):
            files[path.relative_to(REPOSITORY).as_posix()] = path
    missing = [name for name in NEEDED if name not in files]
    if missing:
        raise SystemExit(f"Missing from the release: {', '.join(missing)}")
    return files


def main():
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--tests", action="store_true", help="runs the unit tests first")
    parser.add_argument("--output", type=Path, default=REPOSITORY / "bin" / "Release", help="the folder of the zip")
    options = parser.parse_args()

    version = find_version()
    target = options.output.resolve() / f"v{version}.zip"
    if target.exists():
        raise SystemExit(f"{target} is already there: change the version of the project, or move it.")

    if options.tests:
        print(run("dotnet", "run", "-c", "Release", "--project", TESTS).strip().splitlines()[-1])
    shutil.rmtree(BUILT, ignore_errors=True)
    run("dotnet", "publish", PROJECT, "-c", "Release", "--self-contained", "false", "-o", BUILT)

    files = collect()
    target.parent.mkdir(parents=True, exist_ok=True)
    partial = target.with_suffix(".tmp")
    with zipfile.ZipFile(partial, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as package:
        for name in sorted(files, key=str.lower):
            package.write(files[name], name)
    with zipfile.ZipFile(partial) as package:
        damaged = package.testzip()
    if damaged is not None:
        raise SystemExit(f"{damaged} is damaged in the zip")
    partial.rename(target)
    shutil.rmtree(BUILT, ignore_errors=True)

    print(f"{target}  {len(files)} files, {target.stat().st_size / 1e6:.1f} MB")
    print(f"SHA-256 {hashlib.sha256(target.read_bytes()).hexdigest()}")
    if re.search(rf"^## {re.escape(version)}.*not released", (REPOSITORY / "CHANGELOG.md").read_text(encoding="utf-8"), re.MULTILINE):
        print(f"In CHANGELOG.md the version {version} is still «not released yet»: write the date before publishing it.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
