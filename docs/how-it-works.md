# How it works

From a file to the strokes of the pen. The code is in `src/SparkXPenPlotter/Services`.

![The parts of the program](images/architecture.png)

- [Reading the drawings](#reading-the-drawings)
- [Photographs](#photographs)
- [Shapes](#shapes)
- [Colors](#colors)
- [Copies and equal parts](#copies-and-equal-parts)
- [Order of the strokes](#order-of-the-strokes)
- [Time](#time)
- [Following the printer](#following-the-printer)
- [The guided procedure](#the-guided-procedure)

## Reading the drawings

**SVG** (`SvgParser`). All the path commands, the basic shapes, `use`, `symbol` and nested `svg`, transforms, units, percentages, style sheets, colors of strokes and fills, text, also along a path. A cubic curve is divided in 16 segments, a quadratic one in 12, and arcs every 5°:

$$\mathbf{B}(t) = (1-t)^3 P_0 + 3(1-t)^2 t\, P_1 + 3(1-t)t^2 P_2 + t^3 P_3$$

What cannot be seen is not drawn: hidden or transparent elements, and what is inside `defs`, `clipPath` and `mask`. Embedded images are counted and reported. `cli/pen_plotter.py` contains the same parser without colors and text.

**DXF** (`DxfParser`). Lines, polylines with arcs, circles, ellipses, splines, points, hatches, texts, blocks with their attributes, dimensions, leaders and tables, seen from above; layers that are off or frozen are left out. Solids and 3D surfaces are reported. A DWG has to be saved as DXF first.

**Text** (`TextVectorizer`). The font *Penna* draws each letter with one stroke and is part of the program (`StrokeFont`). With the fonts of Windows the pen follows the outline of the letters, and can fill them. In a series each text takes the place of a copy: all of them have the same scale and are placed by the same frame, the one around the whole list, so that the letters are as high and the rows fall in the same places on every sheet.

## Photographs

The image is reduced to 1400 px, and its transparent parts are taken as white paper.

**Bordi** (`ImageVectorizer`) follows the edges, where the gradient of the brightness is above a threshold and stronger than on its sides:

$$|G| = \sqrt{(\mathbf{K}_x * I)^2 + (\mathbf{K}_y * I)^2}, \quad \mathbf{K}_x = \begin{bmatrix} -1 & 0 & 1 \\ -2 & 0 & 2 \\ -1 & 0 & 1 \end{bmatrix}, \quad \mathbf{K}_y = \mathbf{K}_x^{\mathsf T}$$

The lines are thinned to one pixel, followed from end to end and simplified (Ramer-Douglas-Peucker): a point is kept only if it is farther than $\epsilon$ from the segment that would replace it, with $\epsilon$ of 1.8 px for markers and 1 px for the other tips.

Felt tips leave a blot where they stop, because the ink keeps spreading through the paper with the square root of time (Lucas-Washburn):

$$L(t) = \sqrt{\frac{\gamma\, r \cos\theta}{2\eta}\, t}$$

This is why the shortest strokes of a photo are left out (**Tratti più corti da togliere**).

**Tratteggio** (`ImageShader`) crosses the image with parallel lines, and line $i$ is drawn only where the image is darker than its own threshold:

$$T_i = T_{\text{light}} + (T_{\text{dark}} - T_{\text{light}}) \cdot \operatorname{frac}(0.618\, i)$$

Thanks to the golden ratio two adjacent lines never have similar thresholds, so there is no visible step between a shade and the next. A second family of lines, slanted the other way, covers the darkest areas. **Onde** draws horizontal lines that swing more where the image is dark.

## Shapes

`ShapePainter` draws the shapes as they are seen. With $w$ the width of the line of the tip (1, 0.5 or 0.3 mm):

| **Interno delle forme** | Result | Distance between the lines |
| :--- | :--- | :--- |
| **Vuoto** | Only the outlines that are seen | |
| **Tratteggio** | Lines at 45° | $2.5\,w$ |
| **Pieno** | Covered with ink, going from a line to the next without lifting the pen | $0.75\,w$ |

When one pen draws all the colors, the lighter ones get lines that are farther apart: $d = \min(k / D, 10)\, w$, where $D$ is how dark the color is compared with the darkest of the drawing, and $k$ is 2.5 for **Tratteggio** and 1 for **Pieno**.

`ShapeMap` records which shape is on top in each point of the sheet, in cells of 0.1 mm: the lines covered by something painted later are not drawn. White shapes hide what is behind them and are never filled, unless white is the pen.

With **Vuoto** the user can ask for the covered lines too, by clearing **Nascondi le linee coperte**. There, a shape hides something only if the file gives it a color: an SVG that says nothing paints its shapes black, even when they have been made for their outlines only. For the same reason the hatches of a DXF hide nothing.

## Colors

`PenSet` puts together the colors that are less than 60 apart, as points of a cube with a side of 255: they are the same pen. They are drawn from the lightest to the darkest, and each one is a job of its own on the same sheet. What is on the sheet is saved on the disk at every step.

## Copies and equal parts

`DrawingLayout` places the drawing on the sheet. The copies are as far from one another as asked, or each one is at the center of its part of the sheet:

$$w = \frac{W - (n - 1)\, g}{n}$$

where $W$ is the width of the sheet, $n$ the parts in a row and $g$ the space between them; the same goes for the height. With $g = 0$ the sheet has to be cut, and the pen draws the marks: a line of 5 mm at the two ends of each cut, inside the margins, and a cross where two cuts meet. With $g > 0$ the parts are cards already cut, held by the [tray](../hardware/README.md): between them there is no paper, so the contact cannot be registered there.

Each copy is finished before the next one, going back and forth along the rows.

## Order of the strokes

`StrokeOptimizer`, in this order:

1. removes the lines drawn twice, in either direction;
2. goes each time to the nearest end of the strokes left, and draws the stroke backwards when it is the last one. A grid makes the search fast;
3. improves the route (`StrokeRoute`): pieces of it are turned back to front, or up to three strokes are moved elsewhere, among the 8 nearest neighbors of each end, as long as the travels get shorter;
4. begins the closed lines from the point nearest to what comes before and after them;
5. joins the strokes that begin within 0.1 mm of the end of the previous one, so the pen stays down.

On 10,000 random strokes the travels go from 921 m to 9.2 m in less than two tenths of a second. On routes of 7 strokes, where all the orders can be tried, the result is on average 2.6 % longer than the best one.

The work is counted in steps and not in time: the same drawing always gives the same route, and an interrupted drawing can be recognized.

## Time

The duration comes from the moves of the file, with the speeds and the accelerations read from the printer, and the acceleration chosen for the pen: each move speeds up, goes on and slows down, and in a stroke the corners slow the pen according to their angle. While drawing, the time left is corrected with the time really taken so far.

## Following the printer

`PlotterSession` is the only part that talks to the printer, through Moonraker (`MoonrakerClient`). The operations run one at a time; before each of them the state of the printer is read again, and nothing is reported as done until the printer says so. When an answer is lost, the state of the printer tells whether the command had arrived.

`PrinterCheck` looks at a printer before it is trusted with a pen, and `KlipperConfig` contains the only lines that are changed on it: both are described in [The printer](printer.md).

`PlotRun` follows a job from the byte the printer has read in the file, which gives the stroke and the point of the pen. `SheetStore` keeps on the disk what is on the sheet: this is how a drawing can go on after the application, or the computer, has been switched off.

`PlotterGuide` decides the next step of the complete window. It is a plain function of the state, without the window, and has its own tests.

## The guided procedure

`PlotWizard` decides which page is shown, without the window and without the printer: what it knows is in a `WizardState`, made again at every reading of the printer. The steps (`WizardStep`) are in the order they are made. For each of them it says three things:

| | |
| :--- | :--- |
| Whether it is **wanted** now (`IsWanted`) | The next page is the first one wanted after the current one. A step already made, or that is not needed with this drawing and this printer, is not shown |
| What it **needs** (`FindNeed`) | A drawing, a printer that answers, a Home Z that does not touch the bed, the axes homed, the height of the paper: each of them needs those before it. When one is lost, the procedure goes back to the step that makes it, and says why. Only the steps that depended on it are made again |
| What it **says and does** (`Describe`) | The texts, the picture, the choices, what the user has to tick, the command given to the printer by «Prosegui» |

It believes what the printer says, not what has been pressed: a step is made when its effect is seen. Before the first page of each step there can be an obstacle (`DescribeObstacle`): the network, a print of someone else, Klipper that has stopped.

The first time with a printer, the pen is mounted only after the head has shown that it does not go down. If the printer is stopped in the middle of that movement, the procedure asks why before making it again.

`WizardPanel` shows the pages, `WizardScene` draws their moving pictures, and `MainWindow` does what they ask (`IWizardHost`), with the same methods of the rest of the window: the protections are those of `PlotterSession` in both cases. `WizardStore` keeps the steps made on the disk, and forgets them after 12 hours.
