# SparkX Pen Plotter Studio: turn a Creality SparkX i7 into a pen plotter

[![Latest release](https://img.shields.io/github/v/release/tiadiff/Creality-SparkX-PenPlotter?label=download&color=2ea44f)](https://github.com/tiadiff/Creality-SparkX-PenPlotter/releases/latest)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)
[![MIT license](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

A Windows application that makes a **Creality SparkX i7** draw on paper with a marker, a ballpoint pen or a fineliner, and then turns it back into a 3D printer. Load an SVG file or a picture, check the strokes on the screen and send the drawing over the network.

![SparkX Pen Plotter Studio on Windows: an SVG file turned into the strokes of a pen, on a sheet in the middle of the bed of a Creality SparkX i7](docs/images/creality-sparkx-i7-pen-plotter.png)

**[Download](https://github.com/tiadiff/Creality-SparkX-PenPlotter/releases/latest)** · [Before you start](#before-you-start) · [How to use it](#how-to-use-it) · [Good to know](#good-to-know) · [How it works](#how-it-works)

> **This is an experimental project.** It changes two configuration files of the printer and moves a pen very close to the bed. Read [Before you start](#before-you-start), and stay next to the printer while it draws.

## Features

- **SVG files and pictures.** An SVG is drawn along its lines. A PNG, JPG or BMP becomes strokes along its edges.
- **One click to plotter mode, one click to go back.** The original configuration is saved on the printer first.
- **No heat.** Every drawing begins by turning off the nozzle and the bed.
- **Preview** of the sheet, the margins, the strokes and the moves with the pen up.
- **Test in the air.** The same drawing, 5 mm above the paper.
- **Less travel with the pen up.** The strokes are put in order, and drawn backwards when it is shorter.
- **Settings for each pen:** marker, fine pen or detailed drawing, with the size of the sheet, the heights and the speeds.
- **G-code export,** to look at the file or start it yourself.

The interface is in Italian.

## Before you start

- **The pen goes beside the nozzle.** Two zip ties or a printed clip are enough. The tip must be 10 to 15 mm lower than the nozzle.
- **The bed is 260 × 260 mm and moves back and forth.** An A5 sheet fits, an A4 does not. Tape the sheet on every side.
- **In plotter mode the printer does not know where the bed is.** *Home Z* no longer looks for it: the printer is told that the head is at 25 mm, wherever it is. **Never start a 3D print, a leveling or a calibration in this mode.** Take the pen off and press *Ripristina 3D* first.
- **Never start a drawing from the screen of the printer.** The screen [prepares a 3D print first](https://github.com/joninitaj/SparkX-i7-Pen-Plotter): it touches the bed and heats the nozzle. Use the application, or Fluidd at `http://<address of the printer>:4408`.
- **The first time, try everything without the pen.**

## How to use it

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0), if you do not have it. Download the ZIP of the [latest release](https://github.com/tiadiff/Creality-SparkX-PenPlotter/releases/latest), extract it and start `SparkXPenPlotter.exe`.
2. Type the address of the printer and press *Verifica Connessione*.
3. Press *Prepara Plotter*. The printer restarts in about 15 seconds.
4. Drop an SVG or a picture on the window. Choose the kind of pen, the size of the sheet and the margin.
5. From Fluidd, home Z and raise the head until the pen is well above the bed. Then home X and Y, and bring the head to the middle, X 130 and Y 130. Tape the sheet with its center under the tip.
6. Lower the pen until it just touches the paper. The drawing takes this height as the height of the paper, and lifts the pen before any other move.
7. Press *Test in Aria (Dry-Run)* to see the drawing in the air.
8. Lower the pen to the paper again and press *Avvia disegno su carta*.
9. When you have finished, take the pen off and press *Ripristina 3D*.

Every drawing starts from a pen that touches the paper, so step 6 is needed before each of them.

## Good to know

- **If a part of an SVG is missing or out of place,** convert it to plain paths. The application reads paths, lines, rectangles, circles and polygons. It ignores arcs, ellipses, texts and `transform` attributes.
- **The copies of the configuration are made only once.** After an update of the firmware, and before *Prepara Plotter*, delete `sensorless.cfg.plotter_backup` and `printer.cfg.plotter_backup` from the printer, so that they are made again.
- *Pausa* and *Annulla* stop a drawing. If something goes wrong, turn the printer off.

## How it works

- **From a picture to strokes:** a Sobel filter finds the edges, connected pixels become lines, and the Ramer-Douglas-Peucker algorithm removes the points that are not needed.
- **From strokes to G-code:** the drawing is scaled to fit inside the margins and centered on the bed. Each stroke is followed by the nearest one. `G92` registers the height of the paper, and the pen goes up before the first move.
- **To the printer:** the application talks to Moonraker on port 7125. *Prepara Plotter* changes the part of `sensorless.cfg` that homes Z and, in `printer.cfg`, the pause when there is no filament. *Ripristina 3D* puts them back. Both restart Klipper.

The code has no libraries beyond .NET. `MoonrakerClient.cs` talks to the printer, `SvgParser.cs` and `ImageVectorizer.cs` read the drawings, `GCodeGenerator.cs` writes the G-code: they are in [`Services`](Services).

To convert an SVG without the application, `cli/pen_plotter.py` only needs Python:

```powershell
python cli/pen_plotter.py drawing.svg
```

It writes the G-code and a page with the preview in the current folder.

## Build from source

With the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or later:

```powershell
git clone https://github.com/tiadiff/Creality-SparkX-PenPlotter.git
cd Creality-SparkX-PenPlotter
dotnet build -c Release
```

The program is `bin\Release\net8.0-windows\SparkXPenPlotter.exe`.

## More for the Creality SparkX i7

| Project | What it is for |
| :--- | :--- |
| [CronoPrint](https://github.com/tiadiff/Creality-SparkX-CronoPrint) | Print history, costs, filament spools, statistics and maintenance |
| [Vision AI](https://github.com/tiadiff/Creality-Print-VisionAI) | Spaghetti detection and a sharper camera inside Creality Print |
| [Tray widget](https://github.com/tiadiff/creality-sparkx-widgety) | The state of the print next to the Windows clock |
| [Melody Studio](https://github.com/tiadiff/Creality-PrintMelody) | Your own start, end and alert sounds |
| [Creality Print optimizer](https://github.com/tiadiff/Creality-SparkX-Optimizer) | Fixes for slow startup, freezes and crashes of Creality Print 7.3 |
| [CAD and STL models](https://github.com/tiadiff/SPARKX-i7-CFS-Nano-CAD-Files) | The printer with and without CFS Nano, for FreeCAD and Blender |

## License

[MIT](LICENSE). Creality and SparkX are trademarks of Shenzhen Creality 3D Technology Co., Ltd. This project is not affiliated with Creality.
