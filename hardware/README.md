# Pen holder for the SparkX i7

![The holder on the head, with the gauge, a clip and the square](portapenna.png)

A holder for pens from 8 to 16 mm, up to 14.5 mm with the tongue that protects them, stuck on the front cover of the head: no part of the printer is modified, and with the pen off it can stay there while printing in 3D, because it is higher than the nozzle.

The pen rides on two parallel leaves, 0.8 mm thick. They let it go up by 3.5 mm and keep it vertical, so a sheet that is not perfectly flat, or a height that is not perfect, does not ruin the tip: the force grows slowly instead of all at once.

| | PETG | PLA |
| :--- | :--- | :--- |
| Stiffness, computed | 1.3 N/mm | 2.0 N/mm |
| Each click of **Pressione** (0.05 mm) | 0.07 N | 0.10 N |
| Stress in the leaves at the end of the run | 21 MPa | 32 MPa |

$$k = 2 \cdot \frac{E\, b\, t^3}{L^3}, \qquad \sigma = \frac{3\, E\, t\, z}{L^2} \qquad (b = 14,\ t = 0.8,\ L = 28\ \text{mm};\ E = 2000\ \text{or}\ 3000\ \text{MPa})$$

> **Not tried on a printer yet.** The head has been measured on the [official CAD](https://github.com/CrealityOfficial/SPARKX_I7) of Creality, and the parts have been checked in FreeCAD: closed solids, no interference, stops at the right height. The strength comes from the formulas above and from usual values of the materials. Print the parts, mount them and move the head by hand along all of X before drawing.

## Parts to print

| File | Pieces | Notes |
| :--- | :--- | :--- |
| `stl/slitta_a_lamine.stl` | 1 | PETG if possible. Back on the bed, **no supports**, 0.2 mm layers, 4 walls, 30 % infill. The leaves are two lines of a 0.4 mm nozzle |
| `stl/base_frontale.stl` | 1 | Back on the bed, 4 walls |
| `stl/pomello_vite_M4.stl` | 1 | Seat of the head upwards |
| `stl/linguetta_salvapenna.stl` | 1 | Tongue between the screw and the pen. Lying on one side, so that it bends without breaking |
| `stl/dima_sporgenza_12mm.stl` | 1 | Gauge: how much the tip has to stick out under the nozzle |
| `stl/fermafoglio_magnetico.stl` | 2–4 | Holds the sheet. Seats of the magnets upwards |
| `stl/squadra_magnetica.stl` | 1 | The next sheet goes in the same place as the one before |
| `stl/vassoio_4_biglietti.stl` | 1, if needed | Tray for four cards of 85 × 55 mm. 206.5 × 146.5 mm, no supports |

They are already turned as they have to be printed. `step/` contains the same parts for other CADs, and the assembly.

**Other material**: 2 M3 × 10 screws with a cylindrical head and 2 M3 nuts; 1 M4 × 25 screw with a hexagonal head and 1 M4 nut; double-sided foam tape 1 mm thick, such as VHB, 40 × 40 mm; round magnets 10 × 2 mm (2 for each clip, 3 for the square, 6 for the tray).

## Assembly

1. Press the two M3 nuts in the seats on the back of the **base**, and cover the back with the tape.
2. Clean the front cover with alcohol. Stick the base in the middle of it, under the oval window, 2–3 mm above the lower edge. Press for half a minute, and wait an hour before using it.
3. Screw the **holder** on the base with the two M3 screws. The peg of the base goes in the notch of the block: the block has to move up by about 3.5 mm, and down by half a millimeter.
4. Put the M4 nut in the slot on the right side of the block, push the head of the screw in the **knob**, and screw it from the front. Let the **tongue** hang inside the channel, with its lip on the upper edge and the tip of the screw in its seat: the pen is pressed by the tongue, and is not marked. Leave it out for pens thicker than 14.5 mm.
5. Put the **gauge** under the nozzle, on the sheet, and lower the head until the nozzle touches it. Let the pen slide in the channel until its tip touches the sheet, then tighten the knob. All the pens will stick out by the same length, and the colors will match.

In the application, lower the pen until it touches the sheet, then by another 0.3–0.4 mm: the leaves bend, and the tip keeps touching where the sheet is lower. Now press **Registra contatto**.

## Tray for cards

![The tray, seen from above](vassoio.png)

It holds four business cards already cut, 8 mm from one another. Glue the six magnets from below, and lay it on the bed with its sides parallel to those of the bed: the magnets hold it on the steel sheet.

In the application choose **Foglio**, *Vassoio, 4 biglietti*: sizes, copies and distance are written on their own. Register the contact **nell'angolo**, on the card at the front left: there the tray has a hole, so that the tip can reach the corner of the card. The center of the tray, between the cards, has no paper.

The frame is 1.2 mm thick and the seats of the magnets 3.4 mm. The pen goes from a card to the next 3 mm above the paper, and never over the magnets, which are outside of the cards.

## Position of the pen

With a 12 mm pen the tip is about 22.8 mm to the right of the nozzle and 37.8 mm in front of it. The application measures the exact position when the contact is registered at the center or in the corner of the sheet. The pen reaches about 240 × 220 mm of the bed: the front, and not the last centimeters at the back and on the left.

## Changing the model

`Portapenna_SparkX_i7.FCStd` is a parametric model made with FreeCAD 26.3. Open the spreadsheet `Params`: every size has a name.

| To | Change |
| :--- | :--- |
| hold thicker pens | `penna_max`, `gola_l`, and `blocco_l`, `blocco_p` accordingly |
| make the holder softer | `lama_l` (longer) or `lama_b` (narrower); the thickness should stay a multiple of the width of the line |
| use another gauge | `sporgenza` |
| use other magnets | `magnete_d`, `magnete_h` |
| fit another printer | `frontale_y`: distance of its front from the axis of the nozzle |

The four drawings with the sizes are in [`Tavole_portapenna.pdf`](Tavole_portapenna.pdf), and in the FreeCAD file as TechDraw pages: the holder on the head, the part with the leaves, the base and the accessories, the tray and the tongue. The shape of the head in the model is a simplified one, drawn here from the measured sizes: no geometry of Creality is included.
