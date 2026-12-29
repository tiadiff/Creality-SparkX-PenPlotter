# The printer

What the application knows about the Creality SparkX i7, what it changes on it, and how the height of the paper is kept.

- [Mechanics](#mechanics)
- [Why the factory Home Z breaks pens](#why-the-factory-home-z-breaks-pens)
- [Looking at a printer before trusting it](#looking-at-a-printer-before-trusting-it)
- [Plotter mode and 3D printing mode](#plotter-mode-and-3d-printing-mode)
- [The height of the paper](#the-height-of-the-paper)
- [When the motors are turned off](#when-the-motors-are-turned-off)
- [Heaters and filament sensor](#heaters-and-filament-sensor)
- [The jobs](#the-jobs)
- [Files saved and started by hand](#files-saved-and-started-by-hand)
- [What the firmware does without saying it](#what-the-firmware-does-without-saying-it)

## Mechanics

The SparkX i7 is a **cartesian printer with a moving bed**: the head goes left and right on a linear rail (X), the bed goes back and forth (Y), and two screws lift the gantry (Z).

| | |
| :--- | :--- |
| Bed | 260 × 260 mm, steel sheet coated with PEI |
| Height | 255 mm |
| Limits written in its configuration | 500 mm/s and 10,000 mm/s² for X and Y; 20 mm/s and 100 mm/s² for Z |
| Firmware | Klipper, with Moonraker on port 7125 and Fluidd on port 4408 |

Sources: [Creality](https://www.creality.com), the [official CAD](https://github.com/CrealityOfficial/SPARKX_I7), and the configuration read from a printer. The application reads speeds, accelerations and strokes of the axes from the printer it is connected to: those above are only used before the first connection.

The nozzle can go out of the bed on both sides: on the left there is the lever that cuts the filament, on the right the place where the nozzle is cleaned. With a pen beside it the application only goes **over the bed**, whatever the axes allow.

What this means for a drawing:

- **The sheet moves with the bed**, and has to be fixed. With the default speeds, 25 mm/s while drawing and 50 mm/s in the air, tape or magnets are enough.
- **The pen sticks out beside the nozzle**, and would shake with the accelerations of a print. The jobs move it with 2000 mm/s² (*Impostazioni avanzate*, **Accelerazione**), and give the printer its own value back at the end.
- **Z is slow.** Lifting the pen by 3 mm and lowering it again takes about 0.76 s, so a drawing made of many short strokes spends most of its time doing it. **Alzate corte** (*Impostazioni avanzate*) lifts the pen by 1 mm only when the next stroke begins within 5 mm: about 0.36 s less each time. The sheet has to be flat.

A lift of $h$ with speed $v$ and acceleration $a$ takes

$$t(h) = \begin{cases} \dfrac{h}{v} + \dfrac{v}{a} & h \ge \dfrac{v^2}{a} \\[2ex] 2\sqrt{\dfrac{h}{a}} & h < \dfrac{v^2}{a} \end{cases}$$

## Why the factory Home Z breaks pens

At the factory `G28 Z` runs `PRES_CHECK` and `_HOME_Z`: the head goes down until a sensor feels the nozzle pressing on the bed. A pen sticks out below the nozzle and touches first, the sensor feels nothing, and the head keeps going down until the pen, or the firmware, gives up.

In plotter mode the block of `sensorless.cfg` that homes Z becomes:

```jinja2
{% if home_all or 'Z' in params %}
  # SAFE PLOTTER HOME Z: Prevents pen crash into bed and System Error
  {% if 'PEN' not in params %}
    {action_raise_error("Stampante pronta per la penna: per stampare in 3D premi prima Ripristina stampa 3D in SparkX Pen Plotter Studio")}
  {% endif %}
  BED_MESH_CLEAR
  SET_KINEMATIC_POSITION Z=25.0 SET_HOMED=Z
  G92 Z25.0
  G91
  G1 Z5.0 F600
  G90
  SET_GCODE_VARIABLE MACRO=xyz_ready VARIABLE=z_ready VALUE=1
{% endif %}
```

Klipper is told that the head is at 25 mm, wherever it is, and then lifts it by 5 mm: the pen can only move away from the bed. That Z is a convention, not a measure. The real height comes from the pen itself.

A convention is dangerous for who does not know it. A 3D print, the leveling and the calibrations begin from Home, and then go down to the bed trusting that number. So Home Z is granted only to who asks for it with `G28 PEN1`, as the application does. To anybody else, be it the screen of the printer, Fluidd or a file made for printing, the printer answers with an error, **before anything moves**: Klipper writes all the commands of a macro before executing the first one. `G28 X Y` is always allowed.

`BED_MESH_CLEAR` throws away the shape of the bed that the printer has measured. Klipper lifts and lowers the nozzle to follow it, and at Creality it does so from the moment the printer is turned on: with a conventional height the pen would follow a shape that is not there, and the height of the paper would depend on the place where it is read. Nothing is lost: 3D printing finds it again when Klipper restarts.

This has been tried with the code itself: the reader of commands, `homing_override` and the macro engine of Creality and of the original Klipper, with the configurations that Creality publishes for its K2 printers.

## Looking at a printer before trusting it

**Controlla la stampante** compares the printer with what the pen needs. It only reads, so it can be used at any time, also while the printer is working:

- the state, the heaters, the versions of Klipper and Moonraker;
- the Home Z that Klipper is *running*, and whether `sensorless.cfg` is still the same;
- `enable_force_move`, without which Klipper cannot be told where the pen is: **Prepara plotter** refuses to touch such a printer;
- the variables with which the macros remember what has been homed;
- the name of the filament sensor, `forced_leveling`, the time after which the motors are turned off, the strokes of the axes.

The report, with the parts of the configuration the answers come from, can be copied, and is saved in `%APPDATA%\SparkXPenPlotter\controllo_stampante.txt`.

## Plotter mode and 3D printing mode

**Prepara plotter**:

1. refuses to start while the printer is working, or if Klipper cannot be told where the pen is;
2. downloads `sensorless.cfg` and `printer.cfg`, and stops without touching anything if the block that homes Z is not there;
3. saves `sensorless.cfg.plotter_backup` and `printer.cfg.plotter_backup` on the printer, without ever replacing a good copy with one already in plotter mode;
4. replaces only the Z block, sets `pause_on_runout: false` for the filament sensor, and turns off `forced_leveling` where it is on: some printers of Creality feel the whole bed before the first file they execute, whatever it is;
5. uploads the files, reads them back and compares them;
6. restarts the firmware, and says that it is done only when the configuration *running* in Klipper contains the new block.

**Ripristina stampa 3D** does the opposite with the block of the backup, and leaves alone everything else that has been changed in the meantime. When the files are already right, nothing is written and nothing is restarted.

Without the application: `python cli\manage_printer_config.py --host <address> --restore`. Without a computer that has Python: in the configuration page of Fluidd, copy the text of `sensorless.cfg.plotter_backup` in `sensorless.cfg` and that of `printer.cfg.plotter_backup` in `printer.cfg`, then restart the firmware.

| Badge | Meaning |
| :--- | :--- |
| **Plotter** | Ready for the pen |
| **Stampa 3D** | Factory Home Z: the application does not home the axes and does not start anything |
| **Plotter · da aggiornare** | Prepared by an older version, or `forced_leveling` is on: the main button updates it |
| **Personalizzata** | The Z block is neither the factory one nor ours. **Prepara plotter** replaces it after a backup; **Usa la configurazione attuale** keeps it, for those who know that it does not touch the bed |

The blocks are in `src/SparkXPenPlotter/Services/Printer/KlipperConfig.cs` and in `cli/manage_printer_config.py`, which have to be kept aligned.

## The height of the paper

With the tip resting on the sheet, **Registra contatto** sends:

```gcode
BED_MESH_CLEAR                ; Flat bed: the heights are the same everywhere
SET_GCODE_OFFSET Z=0          ; Remove the corrections made on the previous contact
G90
G92 Z5.003                    ; Here is the paper: 5 mm + 3 µm
G1 Z8.00 F800                 ; Lift the pen
M400
SET_IDLE_TIMEOUT TIMEOUT=7200 ; Only if the motors would be turned off before
```

From now on the paper is at $Z = 5$ mm for every job, which does **not** contain `G92`. The 3 µm are a signature: neither a Home Z nor a file started by hand can leave the same offset, so by reading it the application knows whether the printer still has *this* contact, even after having been closed.

If the tip is touching the center of the sheet, or its front left corner, the position of the pen is computed too, and there is nothing to measure:

$$\text{offset} = P_{\text{point of the sheet}} - P_{\text{nozzle}}$$

**Pressione** corrects the height by 0.05 mm at a time, from 0.5 mm lower to 1 mm higher, also while drawing (`SET_GCODE_OFFSET Z_ADJUST=… MOVE=1`).

## When the motors are turned off

The screen of the SparkX i7 turns the motors off (`M84`) at the end of every job. Klipper then forgets that the axes are homed, but neither their position nor the offset of Z. The application uses this: the next job lifts the pen, homes only X and Y, and goes on with the same height.

```gcode
SET_KINEMATIC_POSITION SET_HOMED=Z                             ; Z is where it was: nothing has moved it
G91
G1 Z…                                                          ; Up to 18 mm above the paper, by 2 mm at least
G90
SET_GCODE_VARIABLE MACRO=xyz_ready VARIABLE=z_ready VALUE=1    ; What the macros remember, if they do
SET_GCODE_VARIABLE MACRO=xyz_ready VARIABLE=z_moved VALUE=1
SET_GCODE_VARIABLE MACRO=xyz_ready VARIABLE=x_ready VALUE=0
SET_GCODE_VARIABLE MACRO=xyz_ready VARIABLE=y_ready VALUE=0
SET_KINEMATIC_POSITION X=1.23 Y=1.23 SET_HOMED=Z               ; A sign: homing has to erase it
G28 X Y
BED_MESH_CLEAR                                                 ; Some macros load the shape of the bed after homing
M400
```

If X and Y are still 1.23, or the macros say that the axes have not been homed, the printer has ignored the command: the motors are turned off again and the application says to wait. The same sign is used by **Azzera assi**.

After homing, the height the printer declares has to be the expected one: with any other value, for example because a customized macro gives a new height to Z, the contact is no longer valid and has to be registered again.

| What happens | The contact |
| :--- | :--- |
| End of a job, long pause, motors off | Is kept. Before using paper the application asks if the pen or the sheet have been changed |
| Home Z, restart of Klipper, printer switched off | Is lost: register it again |
| Another file printed, printer moved by something else | Has to be confirmed |
| Motors off with a customized configuration | Is lost: nobody knows what homing X and Y does there |

**Riaccendi motori**, in the card *Penna*, does the same without starting anything, to move the pen with the arrows.

## Heaters and filament sensor

Without filament the factory macros pause the job and heat the nozzle to 140 °C, next to a pen and a sheet of paper. So:

- in plotter mode the sensor does not pause the jobs, and every file disables it at the beginning and enables it at the end;
- every file begins with `M104 S0`, `M140 S0` and `M106 S0`, and then `BED_MESH_CLEAR`;
- **Pausa** does not use the `PAUSE` macro of the printer: it stops reading the file (`M25`), stores the position (`SAVE_GCODE_STATE`) and lifts the pen by 10 mm;
- if somebody else pauses a drawing, the macro heats the nozzle: the application turns it off as soon as it sees it, and says so. It can also be the camera of the printer, that takes the lines for a print gone wrong: its detection has to be turned off on the screen;
- when the printer refuses a 3D print in plotter mode, the application turns off the bed and the nozzle that the file had begun to heat.

## The jobs

| File | Button | Height |
| :--- | :--- | :--- |
| `plotter_draw.gcode` | **Disegna su carta** | On the paper |
| `plotter_dryrun.gcode` | **Prova in aria** | The same moves, 5 mm above |
| `plotter_outline.gcode` | **Contorno** | A rectangle around the drawing, 5 mm above |

```gcode
; --- CRITICAL: LIFT PEN BEFORE ANY HORIZONTAL MOVE ---
G1 Z23.00 F800 ; Contact already registered: just move above the sheet

; --- BEGIN DRAWING STROKES ---
; Stroke 1/2
G1 X65.00 Y160.00 F3000
G1 Z5.00 F600 ; Pen Down
G1 X68.75 Y163.08 F1500
G1 Z8.00 F800 ; Pen Up
```

- Every move lasts half a second at most: a long line is divided, so that a pause does not have to wait for its end, and the position on the sheet is always known.
- The numbers are written with a point, whatever the language of Windows.
- **Velocità** changes the speed of a running job with `M220`, from 30 % to 200 %. Every job begins and ends at 100 %.
- The acceleration of the pen is set with `M204` at the beginning, and the one of the printer comes back at the end, also when the job is interrupted.
- An interrupted drawing goes on from the last point reached: the file begins with `; Continues an interrupted drawing from stroke N`.

## Files saved and started by hand

A file saved with **Salva su file…** can be started without the application, from Fluidd. It registers the contact on its own, with `G92 Z5.00` as its first move, so every time it is started:

1. the axes have to be homed, with the printer in plotter mode: with **Azzera assi**, or with `G28 PEN1` in the console of Fluidd;
2. the tip has to be touching the paper.

**Do not start it from the touchscreen.** Those who studied the stock firmware ([joninitaj/SparkX-i7-Pen-Plotter](https://github.com/joninitaj/SparkX-i7-Pen-Plotter)) report that the screen first runs the preparation of a 3D print, with the nozzle touching the bed and heating up. We have not been able to verify it on a printer: treat it as true. In plotter mode the first Home of that preparation is refused.

## What the firmware does without saying it

As far as we know Creality has not published the Klipper of the SparkX i7, but it has published the one of its [K2 printers](https://github.com/CrealityOfficial/K2_Series_Klipper), whose macros for Home have the same names. It differs from the original one in ways that matter to a pen. Other facts come from who has used an i7 as a plotter ([joninitaj/SparkX-i7-Pen-Plotter](https://github.com/joninitaj/SparkX-i7-Pen-Plotter)) and from the [profile of the i7 in OrcaSlicer](https://github.com/SoftFever/OrcaSlicer).

| What it does | What could happen | What the application does |
| :--- | :--- | :--- |
| Skips a move that goes out of the limits, instead of refusing it, and counts the next ones from where the nozzle would have arrived | A small step up lowers the pen | Compares the position asked with the real one, and tells Klipper where the nozzle is before moving it |
| Ignores `SET_HOMED`: after `SET_KINEMATIC_POSITION` every axis is taken as homed | X and Y seem homed when they are not | Checks the sign left on X and Y, and the variables of the macros |
| Ignores `G28`, and the start of a file, for some seconds after Klipper has started | The drawing would begin from the wrong place | As above: it says to wait, and nothing moves |
| The macros remember what they have homed even with the motors off | They would move an axis before homing it | Sets their variables first |
| With Z not homed, the macros lift the nozzle without telling it to Klipper | The height of the paper would be wrong by some millimeters | Declares Z homed before `G28 X Y` |
| Follows the shape of the bed it has measured, from when it is turned on; some macros load it again after every Home | The pen goes up and down while it moves, and the height of the paper seems lost after every job | Throws it away before registering the contact, after homing, and at the beginning of every job |
| In some cases stops at Z = −2 mm, and does not say it | The pen would never reach the paper | Gives the head a new height when it gets near that limit |
| The screen turns the motors off (`M84`) at the end of every file | The position is lost, not the height | See [above](#when-the-motors-are-turned-off) |
| `CANCEL_PRINT` lifts the head and cleans the nozzle outside of the bed | The pen goes where there may be no room for it | **Interrompi** does not use it |
| After a power failure it offers to go on with the last file | It does not know where the pen is | Say no: the drawing goes on from the application |

**None of this has been tried on a printer yet**: the simulated one behaves like this with `LAB_FIRMWARE=creality` (see [the tests](../tests/README.md)). For the first time with a real one, follow chapter 3 of the [manual](Guida_utente.pdf), or the guided procedure: the pen is mounted only at the sixth step.
