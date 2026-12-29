# Tests

Nothing in here can reach a real printer.

```powershell
python tests\run_tests.py                      # everything
python tests\run_tests.py unit                 # only the calculations: less than a minute
python tests\run_tests.py window               # the window, against the simulated printer: about ten minutes
python tests\run_tests.py window ui_fill       # one scenario, or more than one
python tests\run_tests.py window --list        # the names of the scenarios
python tests\run_tests.py package              # the program as it is published: about two minutes
```

`--parallel N` says how many windows are open together (4), `--no-build` uses the laboratory already built. Python 3 is enough: no other package is needed.

## Unit tests

`tests/unit` is a program that calls the services directly: parsers, optimizer, G-code, guide, files on the disk. The G-code is executed line by line by a small interpreter that knows where the pen is, and complains if it moves sideways while it is low outside of a stroke.

The guided procedure (`UnitTests.Wizard.cs`) is followed thousands of times by a user who does what is written, on a printer to which anything can happen: the network goes, Klipper stops, the motors are turned off, someone else starts a print, the program is closed. Nothing dangerous must ever be asked, and as soon as the troubles end the drawing has to be done. `dotnet run --project tests\unit -- wizard 10017` tells one of these uses page by page.

## The window and the simulated printer

`tests/window` starts the real window of the application on a desktop that is not shown, and presses its buttons.

| File | What it is |
| :--- | :--- |
| `simulator.py` | Klipper and Moonraker, as far as the application needs them: moves in real time (or faster), homing, offsets, pauses, macros, files, restarts. It records the ink left on the paper, and what should never happen: a pen pushed into the bed, dragged on the sheet, or heated |
| `laboratory.py` | Copies the sources in `obj\lab`, where the address of the printer becomes `127.0.0.1` and the search on the network finds nothing, checks that no other address is left, and builds them |
| `Harness.cs` | Added to that copy: receives the commands of the scenarios and tells the state of the window |
| `hidden_desktop.py` | Starts the windows where the user does not see them |
| `scenarios_*.py` | The scenarios: every function whose name begins with `ui_` |
| `walker.py` | Someone who follows the guided procedure: reads the page, does with his hands what it asks, presses «Prosegui» |

The simulated printer can take the habits of the real one, for all the scenarios:

| Variable | What changes |
| :--- | :--- |
| `LAB_MOTORS_OFF=1` | The motors are turned off at the end of every job, as the SparkX i7 does |
| `LAB_FIRMWARE=creality` | The firmware skips the moves out of its limits, ignores `SET_HOMED`, ignores `G28` while its motors are starting, and its macros remember the axes even when they should not. The list is at the beginning of `simulator.py`, and in [The printer](../docs/printer.md#what-the-firmware-does-without-saying-it) |

```powershell
$env:LAB_MOTORS_OFF = "1"
$env:LAB_FIRMWARE = "creality"
python tests\run_tests.py window
```

The scenarios in `scenarios_firmware.py` always use the second one. `ui_first_day` does what chapter 3 of the manual says for the first time with a real printer, `ui_guided_first_day` does it with the guided procedure.

The pictures taken by the scenarios are in `obj\lab\render`. `tools/make_screenshots.py` uses the same laboratory for those of the documentation.

## The published program

The laboratory builds a copy of the sources. `package` takes instead the zip made by `tools/make_release.py` and runs its very files, unchanged,
through the first day of the manual and a few other scenarios.

| File | What it is |
| :--- | :--- |
| `package.py` | Opens the zip in `obj\lab\package` and checks the protections below before starting anything |
| `PackageHook.cs` | .NET runs it before the program (`DOTNET_STARTUP_HOOKS`). It gives the program another folder for what it remembers, with the address of the simulated printer |

The program ends before it opens if its address is not the one of the simulated printer, and before connecting if it is about to call anything
but `127.0.0.1`. This is tried first with a program that does nothing, and a listener that has to hear nothing. The clipboard and the dialogs
of Windows are the real ones there: `Harness.cs` refuses to press the buttons that use them. While it runs, the program of the
user has to be closed: there can be only one.
