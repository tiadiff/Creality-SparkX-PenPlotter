<p align="center"><img src="docs/images/icon.png" alt="" width="72"></p>

# SparkX Pen Plotter Studio: turn a Creality SparkX i7 into a pen plotter

[![Latest release](https://img.shields.io/github/v/release/tiadiff/Creality-SparkX-PenPlotter?label=download&color=2ea44f)](https://github.com/tiadiff/Creality-SparkX-PenPlotter/releases/latest)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)
[![MIT license](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

A Windows application that turns a **Creality SparkX i7** into a pen plotter. Open a drawing, follow the button at the bottom of the window, and the printer draws it on paper with a marker, a ballpoint or a fineliner. One click brings back the 3D printing configuration. It works over the network, through Klipper and Moonraker.

**[Download](https://github.com/tiadiff/Creality-SparkX-PenPlotter/releases/latest)** · [Quick start](#quick-start) · [Pen holder to print](hardware/README.md) · [Manual (PDF, in Italian)](docs/Guida_utente.pdf) · [Safety](#safety) · [Changes](CHANGELOG.md)

![The main window, with a drawing ready to start](docs/images/window.png)

| The guided procedure: one thing at a time | The first lines, corrected while it draws |
| :---: | :---: |
| ![A page of the guided procedure: the last tenths of a millimeter](docs/images/guided-lower.png) | ![A page of the guided procedure: the drawing has begun](docs/images/guided-lines.png) |

*The interface is in Italian. All the pictures are taken with a simulated printer.*

## What it does

- **Takes you by the hand.** The guided procedure goes from the choice of the drawing to the sheet taken off the bed, one small thing at a time: read, do it, press *Prosegui*. It knows what the printer has lost, goes back to make it again, and says why.
- **Leaves you alone, if you prefer.** In the complete window one main button always performs the next step, and one line says why it is needed. A button that cannot be used now explains the reason in its tooltip.
- **Draws almost anything.** SVG files with styles, colors and text; DXF files from a CAD; photographs, as edges, hatching or waves; texts typed in the window, with a font that draws each letter with a single stroke.
- **Writes in series**: place cards, labels, envelopes. Paste a list, and each row gets its place, on one sheet after the other. The sheet can be divided in equal parts, with the marks to cut it, or replaced by a printed tray that holds four cards already cut.
- **Fills shapes and hides what is behind them**, and draws one color at a time with a guided change of pen.
- **Protects the pen.** Home Z no longer goes down to the bed, the heaters stay off, and every job begins by lifting the pen. While the printer is set up for the pen, it refuses 3D prints and leveling, whoever asks for them.
- **Looks before it touches.** *Controlla la stampante* only reads, and says whether that printer can be used with a pen, and why.
- **Learns the height of the paper once.** Outline, dry run and drawings all use it, even after the printer has turned its motors off at the end of a job.
- **Can be corrected while it draws**: pressure, speed, pause. A drawing that has been interrupted goes on from where it stopped, also after a power failure or after the application has been closed.
- **Shows everything first**: simulation on the screen, outline and dry run in the air, a trial line in the margin.
- **Saves** G-code for the printer, or the sheet at its real size as SVG or PNG.

## Quick start

1. **Mount the pen.** The [`hardware`](hardware/README.md) folder contains a 3D printed holder with elastic leaves, made for the front of the SparkX i7. Two zip ties work too, if the tip is 10–15 mm lower than the nozzle.
2. **Install the application.** Download the zip of the [latest version](https://github.com/tiadiff/Creality-SparkX-PenPlotter/releases/latest), extract it and start `SparkXPenPlotter.exe`. It needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0), and it is not signed: if Windows asks, choose *More info* and then *Run anyway*. The zip also has the manual, the samples and the parts to print. You can [build it yourself](#build-and-test) too.
3. **Follow the guided procedure**, which opens by itself, and press *Prosegui* until the drawing is done. In the complete window the main button does the same: *Apri file…* → *Prepara plotter* → *Azzera assi* → lower the pen until it touches the sheet → *Registra contatto* → *Disegna su carta*.

> **The first time with a real printer**, choose *È la prima volta* in the guided procedure: the same steps, with a check after each of them, and without the pen until the head has shown that it does not go down. Chapter 3 of the manual tells them all. So far the application has only worked with a simulated printer, which behaves like the firmware that Creality publishes.

The complete manual, in Italian, is [`docs/Guida_utente.pdf`](docs/Guida_utente.pdf). In the application, **F1** opens the short one.

## Three things to know about the SparkX i7

- **The bed moves.** It is a cartesian printer: the head goes left and right, the bed goes back and forth. Fix the sheet well, and expect the *Sposta* arrows to move the bed.
- **Start saved files from Fluidd** (`http://<address of the printer>:4408`), not from its touchscreen. According to [who has tried it](https://github.com/joninitaj/SparkX-i7-Pen-Plotter), the screen first prepares a 3D print: it touches the bed, heats the nozzle and purges. The jobs sent by the application do not have this problem.
- **An A4 sheet does not fit** on the 260 × 260 mm bed. An A5 does, and so does an A4 cut to 260 mm.

More in [The printer](docs/printer.md).

## Documentation

| | |
| :--- | :--- |
| [Guida utente (PDF, Italian)](docs/Guida_utente.pdf) | From mounting the pen to solving problems, with pictures |
| [The printer](docs/printer.md) | What is changed on it, how the height of the paper is kept, the G-code |
| [How it works](docs/how-it-works.md) | From a file to the strokes: parsing, shading, filling, order of the strokes, time |
| [Pen holder](hardware/README.md) | Parts to print, assembly, drawings, parametric FreeCAD model |
| [Tests](tests/README.md) | The simulated printer and the scenarios of the window |
| [Changes](CHANGELOG.md) | What is new in each version |

## Build and test

Windows 10 or 11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), or a later one.

```powershell
git clone https://github.com/tiadiff/Creality-SparkX-PenPlotter.git
cd Creality-SparkX-PenPlotter
dotnet build -c Release
```

The program is `bin\Release\net8.0-windows\SparkXPenPlotter.exe`. It has no dependencies other than .NET.

```powershell
python tests\run_tests.py unit      # calculations, less than a minute
python tests\run_tests.py window    # the real window against a simulated printer, about ten minutes
python tools\make_release.py        # the zip of the version, in bin\Release
```

## What is in the repository

| Folder | Contents |
| :--- | :--- |
| `src/SparkXPenPlotter` | The application: `Views` and `Controls` (window), `Services` (`Import`, `Drawing`, `Printer`, `Storage`), `Models`, `Themes` |
| `hardware` | The pen holder and its accessories: FreeCAD, STEP, STL, drawings |
| `samples` | The drawings of the menu *Esempi* |
| `docs` | Documentation and its pictures |
| `tests` | Unit tests, simulated printer, scenarios of the window |
| `tools` | Scripts that make the icon, the samples, the pictures of the documentation, the manual and the zip of a version |
| `cli` | Python scripts to convert files and to change the mode of the printer without the application |

## Command line

The scripts in `cli` need Python 3 and nothing else, except `process_image_to_gcode.py`, which uses `opencv-python` and `numpy`.

| Script | What it does |
| :--- | :--- |
| `pen_plotter.py` | SVG to G-code, with an HTML preview (`--help` lists the options) |
| `converti_in_gcode.bat` | Drop an SVG on it: dry run, drawing and preview are created next to the file |
| `process_image_to_gcode.py` | Edges of one photo with OpenCV |
| `send_to_printer.py` | Uploads a file and, if asked, starts it |
| `manage_printer_config.py` | Plotter mode, or 3D printing mode with `--restore` |

The files made here register the contact on their own: the tip must be touching the paper **every time** one of them is started.

## Safety

- Take the pen off before going back to 3D printing: **Ripristina stampa 3D** restores a Home Z that touches the bed.
- Turn off the detection of defects with the camera, on the screen of the printer: it takes the lines of a pen for a print gone wrong, and its pause heats the nozzle. The application turns it off again, but the drawing stops.
- **Pausa** and **Interrompi** are the ones of the application: those on the screen are made for 3D prints. After a power failure, say no to the printer that offers to go on.
- Stay near the printer during the first drawing with a new pen, and try **Contorno** or **Prova in aria** first.
- **Arresto di emergenza** stops everything at once. After it Klipper has to be restarted, the axes homed and the contact registered again.

## More for the Creality SparkX i7

[**Awesome SparkX i7**](https://github.com/tiadiff/awesome-sparkx-i7) collects the tools, models and guides that everybody has made for this printer. These are mine:

| Project | What it is for |
| :--- | :--- |
| [CronoPrint](https://github.com/tiadiff/Creality-SparkX-CronoPrint) | Print history, costs, filament spools, statistics and maintenance |
| [Vision AI](https://github.com/tiadiff/Creality-Print-VisionAI) | Spaghetti detection and a sharper camera inside Creality Print |
| [Tray widget](https://github.com/tiadiff/creality-sparkx-widgety) | The state of the print next to the Windows clock |
| [Melody Studio](https://github.com/tiadiff/Creality-PrintMelody) | Your own start, end and alert sounds |
| [Creality Print optimizer](https://github.com/tiadiff/Creality-SparkX-Optimizer) | Fixes for slow startup, freezes and crashes of Creality Print 7.3 |
| [CAD and STL models](https://github.com/tiadiff/SPARKX-i7-CFS-Nano-CAD-Files) | The printer with and without CFS Nano, for FreeCAD and Blender |

## License

MIT, see [LICENSE](LICENSE). *Creality* and *SparkX* are trademarks of their owner: this project is not affiliated with it.
