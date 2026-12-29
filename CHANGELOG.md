# Changes

## 1.3.0 – 2026-12-23

**Guided procedure**
- From the choice of the drawing to the sheet taken off the bed, one thing at a time, with a picture for each one and *Prosegui*. The first time it has almost fifty steps, then only those that are needed.
- It opens by itself the first time; later from **Procedura guidata**, at the top of the window, or with Ctrl+G. It can be left and taken up again at any step, also after the application has been closed.
- When the printer loses something – motors turned off, Klipper restarted, head moved by another job – it goes back to the step that makes it again, and says why.
- The first time the axes are homed without the pen, and it asks whether the head has only gone up. After an emergency stop in that moment it asks why before trying again.
- The trial line is made again, lighter or heavier, until it is right. A pen for each color, series on more than one sheet and drawings left half way are guided too.
- On a large window its texts are larger, to be read from the printer.

## 1.2.0 – 2026-12-23

**Drawings**
- DXF files, besides SVG, PNG, JPG, BMP, GIF and TIF.
- Text typed in the window, with single-stroke letters or the fonts of Windows. In a series each row is a text of its own: place cards, labels, envelopes, on one sheet after the other.
- SVG: style sheets, colors, text, also along a path.
- Photographs with hatching or waves, besides edges.
- Shapes empty, hatched or filled; the lines hidden by other shapes are not drawn. With empty shapes they can be asked for.
- One pen for each color, with a guided change of pen.
- Copies side by side, real size, position on the sheet with rulers and mouse, rotation.
- The sheet in equal parts, with the marks to cut it; or a tray with four cards already cut.
- Better order of the strokes: shorter travels, closed lines started from the nearest point.
- Samples ready to be tried, recent files, files opened from Windows or dropped on the window.
- Export as SVG and PNG at real size.

**Printer**
- *Controlla la stampante* reads a printer and says whether it can be used with a pen. Its report can be copied.
- While the printer is set up for the pen it refuses 3D prints, leveling and any Home that is not the one of the application, before moving. The leveling that some printers do before the first file is turned off, and comes back with 3D printing.
- The nozzle and the bed heated by the macros of the printer during a drawing, or by a print that has been refused, are turned off at once.
- The habits of the firmware of Creality are known: the shape of the bed followed from when it is turned on, moves skipped without saying it, Home ignored while the motors are starting, axes remembered with the motors off.
- Acceleration of the pen, 2000 mm/s² unless chosen otherwise; the one of the printer comes back at the end. The pen only goes over the bed.
- The main button always performs the next step.
- The height of the paper is registered once, and stays valid when the printer turns its motors off: only X and Y are homed again. **Riaccendi motori** does it without starting anything.
- Outline, dry run, trial line, simulation on the screen, drawing started from any point.
- Pressure and speed corrected while drawing; pause that does not heat the nozzle.
- Interrupted drawings go on from where they stopped, also after a power failure or after the application has been closed.
- Search of the printer on the network; the connection comes back by itself.
- The configuration files are read back and compared after having been written.
- Optional short lifts between strokes that are near.

**Window**
- Dark and light theme, new icon, quick guide with F1, manual in PDF, Fluidd one click away.
- Unexpected errors are written in `errors.log`, next to the settings.

**Hardware**
- Pen holder with elastic leaves for the SparkX i7, tongue that does not mark the pens, gauge, magnetic clips and square, tray for four cards: FreeCAD, STEP, STL and four drawings.

**Corrected**
- The SparkX i7 is a cartesian printer with a moving bed: the documentation described it as CoreXY.
- The saved files have to be started from Fluidd: the tooltip suggested the screen of the printer.
- Limits of Z used for the estimate before the first connection: 20 mm/s and 100 mm/s².
- A busy disk could stop the window for almost a second at the start of a job: the settings are now written in the background.
- With white shapes only, the filling chosen for the drawing of before was still used, without being shown.

**Repository**
- Sources in `src`, tests in `tests`, samples in `samples`, documentation split in pages.
- `tools/make_release.py` builds the zip of a version, with the manual, the samples and the parts to print.

## 1.1.0 – 2026-11-08

- Python scripts to convert files and to manage the printer without the application.

## 1.0.0 – 2026-11-07

- First version: SVG and images, dry run and drawing, switch between plotter mode and 3D printing mode.
