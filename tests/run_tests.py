"""Runs the tests of the program. None of them can reach a real printer.

    python tests/run_tests.py                      everything
    python tests/run_tests.py unit                 only the calculations: a few seconds
    python tests/run_tests.py window               only the window, against the simulated printer: some minutes
    python tests/run_tests.py window ui_fill       one scenario, or more than one
    python tests/run_tests.py window --list        the names of the scenarios
    python tests/run_tests.py package              the program of the zip made by tools/make_release.py, as it is published
"""

import argparse
import subprocess
import sys
import time
from pathlib import Path

# What is done with the published program: the first day as the guide tells it, and what most depends on its files
ON_PACKAGE = (
    "ui_first_day", "ui_guided_first_day", "ui_examples", "ui_pause_resume_cancel", "ui_colors_after_closing", "ui_print_refused")

tests = Path(__file__).resolve().parent
sys.path.insert(0, str(tests / "window"))


def run_unit_tests():
    project = tests / "unit" / "SparkXPenPlotter.Tests.csproj"
    done = subprocess.run(["dotnet", "run", "-c", "Release", "--project", str(project)], cwd=tests)
    return done.returncode == 0


def find_scenarios():
    import scenarios_basic
    import scenarios_core
    import scenarios_firmware
    import scenarios_functions
    import scenarios_motors
    import scenarios_resume
    import scenarios_tools
    import scenarios_wizard

    found = {}
    modules = (
        scenarios_basic, scenarios_core, scenarios_motors, scenarios_firmware, scenarios_resume, scenarios_functions,
        scenarios_tools, scenarios_wizard)
    for module in modules:
        for name, value in vars(module).items():
            if name.startswith("ui_") and callable(value) and value.__module__ == module.__name__:
                found[name] = value
    return found


def run_window_tests(names, parallel, limit, is_built):
    import laboratory

    scenarios = find_scenarios()
    unknown = [name for name in names if name not in scenarios]
    if unknown:
        print("Scenari sconosciuti:", ", ".join(unknown))
        return False

    if not is_built:
        problems = laboratory.build()
        for problem in problems:
            print(problem)
        if problems:
            return False

    begin = time.time()
    chosen = [scenarios[name] for name in names] or list(scenarios.values())
    outcomes = laboratory.run_scenarios(chosen, parallel, limit, report=lambda text: print(text, flush=True))
    wrong = [outcome.name for outcome in outcomes if not outcome.is_right]
    checks = sum(outcome.checks.count for outcome in outcomes)
    print(f"{len(outcomes) - len(wrong)} scenari su {len(outcomes)}, {checks} controlli, {time.time() - begin:.0f} s")
    if wrong:
        print("Da guardare:", ", ".join(wrong))
    return not wrong


def run_package_tests(names, limit):
    import package

    path = package.find_package()
    print(path)
    obstacle = package.prepare(path)
    if obstacle:
        print(obstacle)
        return False
    return run_window_tests(names or ON_PACKAGE, 1, limit, is_built=True)  # It does not open twice at the same time


def main():
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("what", nargs="?", choices=["all", "unit", "window", "package"], default="all")
    parser.add_argument("names", nargs="*", help="scenarios of the window: all of them without a name")
    parser.add_argument("--list", action="store_true", help="only lists the scenarios of the window")
    parser.add_argument("--parallel", type=int, default=4, help="how many windows at a time (4)")
    parser.add_argument("--limit", type=int, default=300, help="seconds given to each scenario (300)")
    parser.add_argument("--no-build", action="store_true", help="uses the laboratory already built")
    options = parser.parse_args()

    if options.list:
        for name, scenario in find_scenarios().items():
            print(f"{name:28s} {(scenario.__doc__ or '').strip()}")
        return 0

    is_right = True
    if options.what in ("all", "unit"):
        is_right = run_unit_tests()
    if options.what in ("all", "window"):
        is_right = run_window_tests(options.names, options.parallel, options.limit, options.no_build) and is_right
    if options.what == "package":
        is_right = run_package_tests(options.names, options.limit)
    return 0 if is_right else 1


if __name__ == "__main__":
    sys.exit(main())
