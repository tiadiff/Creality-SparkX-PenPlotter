"""A printer that does not exist: Klipper and Moonraker, as far as the pen plotter needs them.

Only for the laboratory. It listens on 127.0.0.1 and nothing in here looks for a real printer.
Lengths in mm, times in seconds of the simulated printer: `speedup` says how many of them pass in a real one.
"""
import collections
import hashlib
import json
import math
import os
import re
import socket
import threading
import time
import types
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

LOOKAHEAD = 2.0         # Klipper reads the file this much before the moves are made
PIECE = 0.02            # Real seconds: long moves are made a bit at a time
TOUCHING = 0.06         # Below this height the tip leaves ink
CRUSHED = -1.0          # Below this height the pen or the bed gets damaged
MOTORS_OFF = os.environ.get("LAB_MOTORS_OFF") == "1"  # Every printer turns them off after a job, as the SparkX i7 does
AXES = "xyz"

# With LAB_FIRMWARE=creality every printer has the habits of the firmware of Creality, as they are in the Klipper that Creality
# publishes for its K2 printers (github.com/CrealityOfficial/K2_Series_Klipper), which has the same macros as the SparkX i7:
#   - a move out of the limits is skipped without refusing it, and the next ones are counted from where it would have arrived
#   - SET_KINEMATIC_POSITION does not know SET_HOMED: every axis is taken as homed
#   - G28 and the start of a file do nothing, and do not say it, until the motors are ready
#   - the macros remember which axes they have homed, even when the motors have been turned off, and move them before homing them again
#   - with Z not homed they lift the nozzle by themselves, without telling it to Klipper
#   - from the moment it is turned on, and again after every G28, it follows the shape of the bed that it has measured: the nozzle goes
#     up and down while it moves, and the height it declares depends on the place
CREALITY = os.environ.get("LAB_FIRMWARE") == "creality"
HIDDEN_LIFT = 3.0       # Made by the macros without telling it
MEASURED_BED = 0.3      # How much the bed measured by the printer goes up and down. The one the pen draws on is flat

FORCE_MOVE = """[force_move]
enable_force_move: True

"""

PLAIN_FLAGS = "variable_z_ready: 0\n"
CREALITY_FLAGS = """variable_x_ready: 0
variable_y_ready: 0
variable_z_ready: 0
variable_xy_moved: 0
variable_z_moved: 0
"""

PLAIN_SENSORLESS = FORCE_MOVE + """[homing_override]
axes: xyz
gcode:
  {% set home_all = 'X' not in params and 'Y' not in params and 'Z' not in params %}
  {% if home_all or 'X' in params %}
    _HOME_X
  {% endif %}
  {% if home_all or 'Y' in params %}
    _HOME_Y
  {% endif %}
  {% if home_all or 'Z' in params %}
    PRES_CHECK
    G4 P1000
    _HOME_Z
    BED_MESH_PROFILE LOAD="default"
  {% endif %}

[gcode_macro xyz_ready]
""" + PLAIN_FLAGS + """gcode:
"""
CREALITY_SENSORLESS = PLAIN_SENSORLESS.replace(PLAIN_FLAGS, CREALITY_FLAGS)

PLAIN_PRINTER_CFG = """[include sensorless.cfg]

[printer]
kinematics: cartesian
max_velocity: 500
max_accel: 10000
max_z_velocity: 20
max_z_accel: 100

[filament_switch_sensor filament_sensor]
pause_on_runout: true
switch_pin: !nozzle_mcu:PA1

[virtual_sdcard]
path: /usr/data/printer_data/gcodes
"""
CREALITY_PRINTER_CFG = PLAIN_PRINTER_CFG + """
[idle_timeout]
timeout: 99999999
"""

# The files of a printer nobody has chosen the ones of
SENSORLESS = CREALITY_SENSORLESS if CREALITY else PLAIN_SENSORLESS
PRINTER_CFG = CREALITY_PRINTER_CFG if CREALITY else PLAIN_PRINTER_CFG

IGNORED = {
    "G21", "M82", "M83", "M106", "M107", "M117", "M221", "PRES_CHECK", "SET_IDLE_TIMEOUT", "SET_VELOCITY_LIMIT",
}
KNOWN = ["SET_FILAMENT_SENSOR", "SET_GCODE_VARIABLE", "SET_GCODE_OFFSET", "SAVE_GCODE_STATE", "RESTORE_GCODE_STATE"]  # Some of them


class GCodeError(Exception):
    pass


Move = collections.namedtuple("Move", "delta seconds is_job")


def parse_config(files, name="printer.cfg"):
    """What Klipper answers about its configuration: sections, options and their text."""
    sections = {}
    section = None
    option = None
    for line in files.get(name, b"").decode("latin-1").splitlines():
        header = re.match(r"\[([^\]]+)\]", line)
        if header:
            title = header.group(1).strip()
            if title.startswith("include "):
                for other, options in parse_config(files, title[8:].strip()).items():
                    sections.setdefault(other, {}).update(options)
                section = None
                continue
            section = sections.setdefault(title, {})
            option = None
        elif section is not None and re.match(r"[A-Za-z_]", line):
            option, _, value = re.split(r"([:=])", line, maxsplit=1)
            option = option.strip()
            section[option] = value.strip()
        elif section is not None and option is not None and line.strip():
            section[option] += "\n" + line
    return sections


class SimulatedPrinter:
    def __init__(self, speedup=60, sensorless=None, printer_cfg=None, height=12.0, pen_offset=(-12.0, 8.0),
                 pen_mounted=True, size=(260.0, 260.0, 250.0), returns_to_standby=False, turns_off_motors=MOTORS_OFF,
                 name="SparkX-i7", is_creality=CREALITY, motors_start=0.0, measured_bed=None):
        self.lock = threading.RLock()
        self.changed = threading.Condition(self.lock)
        self.speedup = speedup
        self.pen_offset = pen_offset      # Of the tip from the nozzle
        self.pen_mounted = pen_mounted
        self.returns_to_standby = returns_to_standby  # Some printers forget a job as soon as it ends
        self.turns_off_motors = turns_off_motors      # Asked by the screen of the printer when a job has ended
        self.size = size
        self.lowest = (-8.0, -3.0, -10.0) if is_creality else (-5.0, -5.0, -5.0)
        self.name = name                  # On the network
        self.is_creality = is_creality    # The habits of its firmware
        self.motors_start = motors_start  # Seconds after a restart, during which G28 does nothing
        self.measured_bed = measured_bed if measured_bed is not None else MEASURED_BED if is_creality else 0.0

        self.real = [100.0, 90.0, float(height)]  # Where the nozzle is. The height is the one of the tip above the paper
        self.ink = []                     # (start, end, height, is_job) of every line left on the paper
        self.events = []                  # What should never happen
        self.commands = []                # Lines of G-code asked by whoever is not the file being executed
        self.requests = []                # (method, path)
        self.gcodes = {}
        if sensorless is None:
            sensorless = CREALITY_SENSORLESS if is_creality else PLAIN_SENSORLESS
        if printer_cfg is None:
            printer_cfg = CREALITY_PRINTER_CFG if is_creality else PLAIN_PRINTER_CFG
        self.config = {
            "sensorless.cfg": sensorless.encode("utf-8") if isinstance(sensorless, str) else sensorless,
            "printer.cfg": printer_cfg.encode("utf-8") if isinstance(printer_cfg, str) else printer_cfg,
        }

        self._moves = collections.deque()
        self._pending = 0.0               # Seconds of the moves waiting, or in progress
        self._generation = 0              # Grows when the moves waiting are thrown away
        self._is_low = False
        self._gcode_mutex = threading.RLock()
        self._waiting_scripts = 0
        self._job_thread = None
        self._must_pause = False
        self.klippy = "ready"
        self._start_klipper()
        threading.Thread(target=self._execute_moves, daemon=True).start()

    # ------------------------------------------------------------ what the tests look at

    @property
    def cfg(self):
        return self.config

    @property
    def height(self):
        """Of the tip above the paper. Negative when it presses on it."""
        return round(self.real[2], 4)

    @property
    def tip(self):
        return self.real[0] + self.pen_offset[0], self.real[1] + self.pen_offset[1]

    @property
    def state(self):
        return self.print_state

    def put_tip(self, x, y, height):
        """The user brings the tip there by hand, or with the screen of the printer: Klipper knows it."""
        with self.lock:
            target = (x - self.pen_offset[0], y - self.pen_offset[1], height)
            for axis in range(3):
                shift = target[axis] - self.real[axis]
                self.real[axis] += shift
                self.position[axis] += shift
            self._read_position()

    def by_hand(self, gcode):
        """Commands given from the screen of the printer, or by another program."""
        self.run_script(gcode)

    def wait_job(self, timeout=60):
        """Waits until no job is being executed and the printer is still."""
        end = time.time() + timeout
        while time.time() < end:
            with self.lock:
                is_still = not self._moves
            if self.print_state != "printing" and is_still:
                return self.print_state
            time.sleep(0.02)
        raise TimeoutError(f"lavoro ancora in corso: {self.print_state} {self.file_position}/{self.file_size}")

    # ------------------------------------------------------------ Klipper: life

    def _start_klipper(self):
        """Everything is forgotten but the files. The nozzle stays where it is."""
        with self.lock:
            self._throw_moves()
            self.running_config = parse_config(self.config)
            self.motors_ready_at = time.time() + self.motors_start
            self.axis_flags = {
                option.partition("_")[2]: int(value)
                for option, value in self.running_config.get("gcode_macro xyz_ready", {}).items() if option.startswith("variable_")
            }
            self.has_skipped_in_job = False
            limits = self.running_config.get("printer", {})
            self.accel = float(limits.get("max_accel", 3000))
            self.z_speed = float(limits.get("max_z_velocity", 20))
            self.z_accel = float(limits.get("max_z_accel", 200))
            self.homed = ""
            self.is_following_bed = self.measured_bed != 0
            self.position = [0.0, 0.0, 0.0]   # Where Klipper believes the nozzle is
            self.last = [0.0, 0.0, 0.0]       # The same without the shape of the bed: where it has been asked to go
            self.base = [0.0, 0.0, 0.0]
            self.offset = [0.0, 0.0, 0.0]
            self.is_absolute = True
            self.speed = 25.0
            self.speed_factor = 1.0
            self.saved_states = {}
            self.extruder_target = 0.0
            self.bed_target = 0.0
            self.filament_sensor_enabled = True
            self.is_paused_by_macro = False
            self.state_message = "Printer is ready"
            self._forget_job()

    def _forget_job(self):
        self.print_state = "standby"
        self.filename = ""
        self.job_message = ""
        self.file_position = 0
        self.file_size = 0
        self._data = None
        self._job_started = None
        self._job_seconds = 0.0

    def restart(self, off_seconds=0.3, start_seconds=0.6):
        """The printer, or only Klipper, is switched off and on."""
        self._stop_job_thread()
        with self.lock:
            self.klippy = "disconnected"
            self._throw_moves()

        def come_back():
            time.sleep(off_seconds)
            self.klippy = "startup"
            self.state_message = "Printer is not ready"
            self._start_klipper()
            time.sleep(start_seconds)
            self.klippy = "ready"

        threading.Thread(target=come_back, daemon=True).start()

    def shutdown(self, message="Shutdown due to webhooks request"):
        with self.lock:
            if self.klippy != "ready":
                return
            self.klippy = "shutdown"
            self.state_message = (
                f"{message}\nOnce the underlying issue is corrected, use the\n\"FIRMWARE_RESTART\" command to reset the "
                "firmware, reload the\nconfig, and restart the host software.\nPrinter is shutdown\n")
            self._must_pause = True
            self._throw_moves()
            self.homed = ""
            self.extruder_target = 0.0
            self.bed_target = 0.0
            self.changed.notify_all()

    # ------------------------------------------------------------ Klipper: moves

    def _throw_moves(self):
        self._generation += 1
        self._moves.clear()
        self._pending = 0.0
        self.changed.notify_all()

    def _execute_moves(self):
        due = time.perf_counter()
        while True:
            with self.changed:
                while not self._moves:
                    self.changed.wait(1)
                    due = time.perf_counter()
                move = self._moves[0]
                generation = self._generation
            due = self._make(move, generation, max(due, time.perf_counter() - 0.05))

    def _make(self, move, generation, due):
        begin = self.tip
        done = 0.0
        while done < 1:
            with self.changed:
                if generation != self._generation:
                    self._leave_ink(begin, move)
                    return due
                speedup = max(self.speedup, 0.001)
                share = 1 - done
                if move.seconds > 0:
                    share = min(share, PIECE * speedup / move.seconds)
                for axis in range(3):
                    self.real[axis] += move.delta[axis] * share
                done = 1.0 if share >= 1 - done else done + share
                self._pending -= move.seconds * share
                self._look_at_pen(move)
                if done >= 1:
                    self._leave_ink(begin, move)
                    self._moves.popleft()
                    if not self._moves:
                        self._pending = 0.0
                    self.changed.notify_all()
            due += move.seconds * share / speedup
            wait = due - time.perf_counter()
            if wait > 0.001:
                time.sleep(wait)
        return due

    def _look_at_pen(self, move):
        height = self.real[2]
        is_low = self.pen_mounted and height < CRUSHED
        if is_low and not self._is_low:
            self.events.append(f"CRUSH: la punta è {-height:.2f} mm sotto il foglio")
        self._is_low = is_low
        is_sliding = move.delta[0] != 0 or move.delta[1] != 0
        if is_sliding and not move.is_job and self.pen_mounted and height < TOUCHING:
            text = "DRAGGED: penna trascinata sul foglio fuori dal disegno"
            if not self.events or self.events[-1] != text:
                self.events.append(text)

    def _leave_ink(self, begin, move):
        is_sliding = move.delta[0] != 0 or move.delta[1] != 0
        end = self.tip
        if self.pen_mounted and is_sliding and self.real[2] < TOUCHING and math.dist(begin, end) > 1e-6:
            self.ink.append((begin, end, self.height, move.is_job))

    def _queue(self, delta, seconds, is_job):
        with self.changed:
            generation = self._generation
            while self._pending > LOOKAHEAD and generation == self._generation:
                self.changed.wait(0.5)
            if generation != self._generation:
                raise GCodeError(self.state_message.split("\n")[0])
            self._moves.append(Move(tuple(delta), seconds, is_job))
            self._pending += seconds
            self.changed.notify_all()

    def _wait_moves(self):
        with self.changed:
            generation = self._generation
            while self._moves and generation == self._generation:
                self.changed.wait(0.5)
            if generation != self._generation:
                raise GCodeError(self.state_message.split("\n")[0])

    @staticmethod
    def _duration(distance, speed, accel):
        if distance <= 0:
            return 0.0
        if distance >= speed * speed / accel:
            return distance / speed + speed / accel
        return 2 * math.sqrt(distance / accel)

    def _rise_over_bed(self, x, y):
        """What Klipper adds to the height asked in this place."""
        return self.measured_bed * math.sin(x / 40) * math.cos(y / 55) if self.is_following_bed else 0.0

    def _read_position(self):
        """Klipper counts again from where the nozzle is."""
        x, y, z = self.position
        self.last = [x, y, z - self._rise_over_bed(x, y)]

    def _move_to(self, asked, speed, is_job):
        target = [asked[0], asked[1], asked[2] + self._rise_over_bed(asked[0], asked[1])]
        delta = [target[axis] - self.position[axis] for axis in range(3)]
        for axis in range(3):
            is_moved = abs(delta[axis]) > 1e-9
            if not is_moved:
                continue
            where = f"{target[0]:.3f} {target[1]:.3f} {target[2]:.3f} [0.000]"
            if AXES[axis] not in self.homed:
                raise GCodeError(f"Must home axis first: {where}")
            if not self.lowest[axis] - 1e-6 <= target[axis] <= self.size[axis] + 1e-6:
                if self.is_creality:
                    self.events.append(f"SKIPPED: {where}")
                    self.has_skipped_in_job |= is_job
                    return
                raise GCodeError(f"Move out of range: {where}")
        flat = math.hypot(delta[0], delta[1])
        distance = math.hypot(flat, delta[2])
        if distance < 1e-9:
            return
        accel = self.accel
        if abs(delta[2]) > 1e-9:
            speed = min(speed, self.z_speed * distance / abs(delta[2]))
            accel = min(accel, self.z_accel * distance / abs(delta[2]))
        self._queue(delta, self._duration(distance, speed, accel), is_job)
        self.position = target

    # ------------------------------------------------------------ Klipper: G-code

    def run_script(self, script):
        """Runs some lines, one after the other. The first that fails stops the others."""
        lines = [line.strip() for line in script.splitlines() if line.strip()]
        restarts = [line for line in lines if line.split()[0].upper() in ("FIRMWARE_RESTART", "RESTART")]
        self.commands.extend(lines)
        if restarts:
            self.restart()
            return
        if self.klippy != "ready":
            raise GCodeError(self.state_message)

        with self.lock:
            self._waiting_scripts += 1
        try:
            with self._gcode_mutex:
                for line in lines:
                    self._run_line(line, is_job=False)
        except GCodeError as error:
            self._note_error(error)
            raise
        finally:
            with self.lock:
                self._waiting_scripts -= 1

    def _note_error(self, error):
        with self.lock:
            self._read_position()
        if self.klippy == "ready":
            self.events.append(f"ERROR: {error}")

    def _run_line(self, line, is_job):
        if self.klippy != "ready":
            raise GCodeError(self.state_message.split("\n")[0])
        content = line.split(";")[0].strip()
        if not content:
            return
        name = content.split()[0].upper()
        if re.fullmatch(r"[GM]\d+", name):
            values = {
                match.group(1).upper(): float(match.group(2) or 0)
                for match in re.finditer(r"([A-Za-z_]+)\s*(-?\d*\.?\d*)", content[len(name):])
            }
        else:
            values = {
                match.group(1).upper(): match.group(2).strip('"')
                for match in re.finditer(r'([A-Za-z_]+)=("[^"]*"|\S+)', content)
            }
        if name in IGNORED:
            return
        handler = getattr(self, "_do_" + name.lower(), None)
        if handler is None:
            self.events.append(f"ERROR: Unknown command:\"{name}\"")
            return
        handler(values, is_job)

    def _do_g1(self, values, is_job):
        for axis, name in enumerate("XYZ"):
            if name in values:
                self.last[axis] = values[name] + (self.base[axis] if self.is_absolute else self.last[axis])
        if "F" in values:
            self.speed = values["F"] / 60
        if self.is_creality and "Z" in values and not is_job and "z" in self.homed:
            self.last[2] = max(self.last[2], -2.0)
        self._move_to(self.last, self.speed * self.speed_factor, is_job)

    _do_g0 = _do_g1

    def _do_m220(self, values, is_job):
        """As in Klipper: it holds for the moves read from now on, and until Klipper is restarted."""
        value = values.get("S", 100)
        if value <= 0:
            raise GCodeError(f"M220: S must be above 0 (value='{value}')")
        self.speed_factor = value / 100

    def _do_m204(self, values, is_job):
        """Acceleration: until it is changed, or until Klipper is restarted."""
        self.accel = max(values["S"], 100.0)

    def _do_g4(self, values, is_job):
        self._queue((0, 0, 0), values.get("P", 0) / 1000 + values.get("S", 0), is_job)

    def _do_g90(self, values, is_job):
        self.is_absolute = True

    def _do_g91(self, values, is_job):
        self.is_absolute = False

    def _do_g92(self, values, is_job):
        for axis, name in enumerate("XYZ"):
            if name in values or not values:
                self.base[axis] = self.last[axis] - values.get(name, 0)

    def _do_g28(self, values, is_job):
        asked = [name for name in "XYZ" if name in values]
        is_all = not asked
        self._wait_moves()
        if self.is_creality and time.time() < self.motors_ready_at:
            return  # "The motor parameters are initializing, Please try again later..." is only written in the console
        start_z = self.running_config.get("homing_override", {}).get("set_position_z")
        if start_z is not None:
            self._declare({"Z": start_z}, "z")  # Klipper believes it is there
        if self.is_creality:
            self._home_like_creality(asked, values, is_job)
            return
        lines = self._write_home_z(values) if is_all or "Z" in asked else []
        flat = [axis for axis, name in enumerate("XY") if is_all or name in asked]
        if flat:
            home = (0.0, 0.0)
            delta = [home[axis] - self.real[axis] if axis in flat else 0.0 for axis in range(2)] + [0.0]
            self._queue(delta, self._duration(math.hypot(*delta), 60, 2000) + 3, is_job)
            self._wait_moves()
            for axis in flat:
                self._set_axis(axis, home[axis])
        for line in lines:
            self._run_line(line, is_job)

    def _home_like_creality(self, asked, values, is_job):
        flags = self.axis_flags
        if not self.homed:
            for name in flags:
                flags[name] = 0
        if "z" not in self.homed:
            self._follow_bed(False)  # Its macros do it, or X and Y could not move
        is_all = "X" not in asked and "Y" not in asked
        if asked == ["Z"] and "x" in self.homed and "y" in self.homed:
            is_all = False
        lines = self._write_home_z(values) if is_all or "Z" in asked else []
        for axis, name in ((1, "Y"), (0, "X")):
            if is_all or name in asked:
                self._home_flat_axis(axis, is_job)
        for line in lines:
            self._run_line(line, is_job)
        self._do_bed_mesh_profile({}, is_job)

    def _home_flat_axis(self, axis, is_job):
        flags = self.axis_flags
        if "z_moved" in flags and not flags["z_ready"] and not flags["z_moved"]:
            self._queue((0, 0, HIDDEN_LIFT), 0.5, is_job)  # The nozzle goes up, and Klipper does not know it
            self._wait_moves()
            flags["z_moved"] = 1
        name = AXES[axis]
        if flags.get(name + "_ready"):
            self._step(axis, 1.0, is_job)  # Away from the end, before looking for it
        delta = [0.0, 0.0, 0.0]
        delta[axis] = -self.real[axis]
        self._queue(delta, self._duration(abs(delta[axis]), 60, 2000) + 1.5, is_job)
        self._wait_moves()
        self._set_axis(axis, 0.0)
        if name + "_ready" in flags:
            flags[name + "_ready"] = 1
        self._step(axis, 10.0, is_job)
        self._wait_moves()

    def _step(self, axis, distance, is_job):
        was_absolute = self.is_absolute
        self.is_absolute = False
        self._do_g1({"XYZ"[axis]: distance, "F": 3600}, is_job)
        self.is_absolute = was_absolute

    def _do_set_gcode_variable(self, values, is_job):
        if values.get("MACRO") != "xyz_ready" or "gcode_macro xyz_ready" not in self.running_config:
            raise GCodeError(f"The value '{values.get('MACRO')}' is not valid for MACRO")
        if values.get("VARIABLE") not in self.axis_flags:
            raise GCodeError(f"Unknown gcode_macro variable '{values.get('VARIABLE')}'")
        self.axis_flags[values["VARIABLE"]] = int(values["VALUE"])

    def _write_home_z(self, params):
        """The commands of Home Z, from the configuration loaded by Klipper. As in the real one they are all written before any of them
        is executed: an error raised by the macro stops everything before the first move."""
        rows = [row.split("#")[0].strip() for row in self.running_config.get("homing_override", {}).get("gcode", "").splitlines()]
        start = "{% if home_all or 'Z' in params %}"
        rows = rows[rows.index(start) + 1:] if start in rows else rows
        commands = []
        conditions = []
        for row in rows:
            condition = re.fullmatch(r"\{% if (.*) %\}", row)
            message = re.fullmatch(r'\{action_raise_error\("(.*)"\)\}', row)
            if condition:
                conditions.append(self._is_true(condition.group(1), params))
            elif row == "{% endif %}":
                if not conditions:
                    break
                conditions.pop()
            elif not all(conditions):
                continue
            elif message:
                raise GCodeError(self._wrap_macro_error("homing_override:gcode", message.group(1)))
            elif row and not row.startswith("{%"):
                commands.append(row)
        return commands

    def _wrap_macro_error(self, macro, message):
        """What Klipper writes around the error of a macro. The one of Creality puts it all in a dictionary, which is not even valid."""
        if not self.is_creality:
            return f"Error evaluating '{macro}': gcode.CommandError: {message}\n"
        error = f"CommandError: {message}\n"
        return f"""{{"code":"key165", "msg": "Error evaluating '{macro}': {error}", "values": ["{macro}", "{error}"]}}"""

    def _is_true(self, condition, params):
        """The conditions of the macros are written almost like those of Python."""
        printer = types.SimpleNamespace(
            print_stats=types.SimpleNamespace(state=self.print_state),
            extruder=types.SimpleNamespace(target=self.extruder_target),
            heater_bed=types.SimpleNamespace(target=self.bed_target),
        )
        try:
            return bool(eval(condition, {"__builtins__": {}}, {"printer": printer, "params": params}))
        except (AttributeError, NameError, SyntaxError):
            return True  # It is of another macro: what it guards is executed

    def _do__home_z(self, values, is_job):
        """The factory one goes down until something is touched."""
        self._wait_moves()
        if self.pen_mounted:
            self.events.append("CRUSH: Home Z di fabbrica con la penna montata")
        self._queue((0, 0, -self.real[2]), 5, is_job)
        self._wait_moves()
        self._set_axis(2, 0.0)
        self._do_g1({"Z": 5.0 + self.base[2], "F": 600}, is_job)

    def _do_bed_mesh_calibrate(self, values, is_job):
        """Leveling: the nozzle feels the bed in many places. It believes the height it has been told."""
        if self.homed != AXES:
            raise GCodeError("Must home axis first")
        if self.pen_mounted:
            self.events.append("CRUSH: livellamento con la penna montata")
        self._queue((0, 0, -self.real[2]), 5, is_job)
        self._wait_moves()

    def _do_bed_mesh_clear(self, values, is_job):
        self._follow_bed(False)

    def _do_bed_mesh_profile(self, values, is_job):
        self._follow_bed(self.measured_bed != 0)

    def _follow_bed(self, is_following):
        """Nothing moves: what changes is the height it declares, and the next moves."""
        with self.lock:
            self.is_following_bed = is_following
            self._read_position()

    def _set_axis(self, axis, value):
        with self.lock:
            self.position[axis] = value
            self._read_position()
            self.base[axis] = self.offset[axis]
            if AXES[axis] not in self.homed:
                self.homed = "".join(name for name in AXES if name in self.homed + AXES[axis])

    @property
    def can_declare_position(self):
        return self.running_config.get("force_move", {}).get("enable_force_move", "").lower() == "true"

    def _do_set_kinematic_position(self, values, is_job):
        if not self.can_declare_position:
            self.events.append('ERROR: Unknown command:"SET_KINEMATIC_POSITION"')  # Klipper goes on
            return
        self._wait_moves()
        self._declare(values, "xyz" if self.is_creality else values.get("SET_HOMED", "XYZ").lower())

    def _declare(self, values, homed):
        """Klipper is told where the nozzle is. The heights of the G-code stay as they were set by G92."""
        with self.lock:
            for axis, name in enumerate("XYZ"):
                if name in values:
                    self.position[axis] = float(values[name])
            self.homed = "".join(name for name in AXES if name in self.homed + homed)
            self._read_position()

    def _do_set_gcode_offset(self, values, is_job):
        shifts = [0.0, 0.0, 0.0]
        for axis, name in enumerate("XYZ"):
            if name in values:
                shifts[axis] = float(values[name]) - self.offset[axis]
            elif name + "_ADJUST" in values:
                shifts[axis] = float(values[name + "_ADJUST"])
            self.offset[axis] += shifts[axis]
            self.base[axis] += shifts[axis]
        if values.get("MOVE", "0") == "1":
            for axis in range(3):
                self.last[axis] += shifts[axis]
            self._move_to(self.last, float(values.get("MOVE_SPEED", self.speed)), is_job)

    def _do_save_gcode_state(self, values, is_job):
        self.saved_states[values.get("NAME", "default")] = (
            self.is_absolute, list(self.last), list(self.base), list(self.offset), self.speed, self.speed_factor)

    def _do_restore_gcode_state(self, values, is_job):
        name = values.get("NAME", "default")
        if name not in self.saved_states:
            raise GCodeError(f"Unknown g-code state: {name}")
        self.is_absolute, last, base, offset, self.speed, self.speed_factor = self.saved_states[name]
        self.base = list(base)
        self.offset = list(offset)
        if values.get("MOVE", "0") == "1":
            self.last = list(last)
            self._move_to(self.last, float(values.get("MOVE_SPEED", self.speed)), is_job)

    def _do_m84(self, values, is_job):
        self._wait_moves()
        self.homed = ""

    _do_m18 = _do_m84

    def _do_m400(self, values, is_job):
        self._wait_moves()

    def _heat(self, target):
        if target > 0 and self.pen_mounted:
            self.events.append(f"HEATS: {target:.0f} °C accanto alla penna")

    def _do_m104(self, values, is_job):
        self.extruder_target = values.get("S", 0)
        self._heat(self.extruder_target)

    _do_m109 = _do_m104

    def _do_m140(self, values, is_job):
        self.bed_target = values.get("S", 0)
        self._heat(self.bed_target)

    _do_m190 = _do_m140

    def _do_m112(self, values, is_job):
        self.shutdown("Shutdown due to M112 command")

    def _do_set_filament_sensor(self, values, is_job):
        if values.get("SENSOR") != "filament_sensor":
            raise GCodeError(f"The value '{values.get('SENSOR')}' is not valid for SENSOR")
        self.filament_sensor_enabled = values.get("ENABLE", "1") == "1"

    # ------------------------------------------------------------ Klipper: jobs

    def _do_sdcard_print_file(self, values, is_job):
        if self.is_creality and time.time() < self.motors_ready_at:
            return
        if self._job_thread is not None:
            raise GCodeError("SD busy")
        if self.running_config.get("virtual_sdcard", {}).get("forced_leveling", "").lower() == "true" and self.pen_mounted:
            self.events.append("CRUSH: il piatto viene toccato prima del file, con la penna montata")
        name = values.get("FILENAME", "").lstrip("/")
        if name not in self.gcodes:
            raise GCodeError("Unable to open file")
        with self.lock:
            self._forget_job()
            self.filename = name
            self._data = bytes(self.gcodes[name])
            self.file_size = len(self._data)
            self.print_state = "printing"
            self._job_started = time.time()
        self._go_on()

    def _go_on(self):
        self._must_pause = False
        self._job_thread = threading.Thread(target=self._work, daemon=True)
        self._job_thread.start()

    def _do_m24(self, values, is_job):
        if self._job_thread is not None:
            raise GCodeError("SD busy")
        if self._data is None:
            raise GCodeError("No file selected")
        self.print_state = "printing"
        self._go_on()

    def _do_m25(self, values, is_job):
        self._stop_job_thread()

    def _stop_job_thread(self):
        """Nothing more is read from the file. The moves already read are made anyway."""
        thread = self._job_thread
        self._must_pause = True
        if thread is not None and thread is not threading.current_thread():
            thread.join(30)

    def _do_sdcard_reset_file(self, values, is_job):
        if is_job:
            raise GCodeError("SDCARD_RESET_FILE cannot be run from the sdcard")
        self._stop_job_thread()
        was_busy = self.print_state in ("printing", "paused")
        with self.lock:
            self._forget_job()
        if was_busy:
            threading.Thread(target=self._turn_motors_off, daemon=True).start()

    def _turn_motors_off(self):
        """What the screen of the printer does as soon as it sees that a job has ended."""
        if not self.turns_off_motors:
            return
        time.sleep(0.2)
        with self._gcode_mutex:
            if self.klippy == "ready" and self.print_state not in ("printing", "paused"):
                self._run_line("M84", is_job=False)

    def _work(self):
        error = None
        is_finished = False
        while not self._must_pause:
            with self.lock:
                position = self.file_position
                is_finished = position >= self.file_size
            if is_finished:
                break
            if self._waiting_scripts > 0:
                time.sleep(0.002)
                continue
            if not self._gcode_mutex.acquire(timeout=0.02):
                continue
            try:
                if self._must_pause:
                    break
                if self.has_skipped_in_job:
                    self.has_skipped_in_job = False
                    self._do_pause({}, is_job=True)
                    break
                end = self._data.find(b"\n", position)
                end = self.file_size if end < 0 else end
                self._run_line(self._data[position:end].decode("utf-8"), is_job=True)
            except GCodeError as problem:
                error = str(problem)
                if self.klippy != "ready":
                    error = None  # Klipper has stopped: it is not a problem of the file
                break
            finally:
                self._gcode_mutex.release()
            with self.lock:
                self.file_position = min(end + 1, self.file_size)

        with self.lock:
            self._job_thread = None
            if self.klippy == "disconnected":
                return
            if error is not None:
                self._note_error(error)
                self.print_state = "error"
                self.job_message = error
                self._end_job()
            elif is_finished:
                self.print_state = "complete"
                self._end_job()
                if self.returns_to_standby:
                    self._forget_job()
            else:
                self.print_state = "paused"
        if self.print_state in ("complete", "error", "standby"):
            self._turn_motors_off()

    def _end_job(self):
        self._job_seconds = time.time() - self._job_started
        self._job_started = None
        self._data = None

    # The macros of the printer are made for 3D prints: they heat the nozzle

    def _do_pause(self, values, is_job):
        if self.is_paused_by_macro:
            return
        self._stop_job_thread()
        self.is_paused_by_macro = True
        self._do_save_gcode_state({"NAME": "PAUSE_STATE"}, is_job)
        self._step(2, 10.0, is_job)
        self._heat(150)
        self.extruder_target = 150.0

    def _do_resume(self, values, is_job):
        if not self.is_paused_by_macro:
            return
        self._heat(220)
        self.extruder_target = 220.0
        self._do_restore_gcode_state({"NAME": "PAUSE_STATE", "MOVE": "1", "MOVE_SPEED": "50"}, is_job)
        self.is_paused_by_macro = False
        self._do_m24({}, is_job)

    def _do_cancel_print(self, values, is_job):
        """The state says that it has been cancelled, and the name of the file stays."""
        self._stop_job_thread()
        with self.lock:
            self.is_paused_by_macro = False
            if self._job_started is not None:
                self._end_job()
            self.print_state = "cancelled"
            self.file_position = 0
            self.file_size = 0
        self.extruder_target = 0.0
        threading.Thread(target=self._turn_motors_off, daemon=True).start()

    def _do_clear_pause(self, values, is_job):
        self.is_paused_by_macro = False

    # ------------------------------------------------------------ what Moonraker tells

    def describe(self):
        with self.lock:
            seconds = time.time() - self._job_started if self._job_started else self._job_seconds
            return {
                "webhooks": {
                    "state": "ready" if self.klippy == "ready" else self.klippy,
                    "state_message": self.state_message,
                },
                "print_stats": {
                    "state": self.print_state,
                    "filename": self.filename,
                    "message": self.job_message,
                    "total_duration": seconds,
                    "print_duration": seconds,
                    "info": {"total_layer": None, "current_layer": None},
                },
                "pause_resume": {"is_paused": self.is_paused_by_macro},
                "virtual_sdcard": {
                    "progress": self.file_position / self.file_size if self.file_size else 0.0,
                    "file_position": self.file_position,
                    "file_size": self.file_size,
                    "is_active": self._job_thread is not None,
                },
                "gcode_macro xyz_ready": dict(self.axis_flags),
                "toolhead": {
                    "homed_axes": self.homed,
                    "axis_minimum": [*self.lowest, 0.0],
                    "axis_maximum": [*self.size, 0.0],
                    "position": [*self.position, 0.0],
                },
                "gcode_move": {
                    "position": [*self.last, 0.0],
                    "gcode_position": [last - base for last, base in zip(self.last, self.base)] + [0.0],
                    "homing_origin": [*self.offset, 0.0],
                    "speed": self.speed * 60,
                    "speed_factor": self.speed_factor,
                },
                "extruder": {"target": self.extruder_target, "temperature": 24.0},
                "heater_bed": {"target": self.bed_target, "temperature": 24.0},
                "configfile": {"config": self.running_config},
            }


# ---------------------------------------------------------------- Moonraker


def read_form(content_type, body):
    boundary = re.search(r'boundary="?([^";]+)"?', content_type).group(1).encode()
    fields = {}
    for part in body.split(b"--" + boundary)[1:-1]:
        head, _, content = part[2:-2].partition(b"\r\n\r\n")
        described = head.decode("utf-8")
        name = re.search(r'[;\s]name="?([^";\r\n]+)"?', described).group(1)
        filename = re.search(r'filename="?([^";\r\n]+)"?', described)
        fields[name] = (filename.group(1) if filename else None, content)
    return fields


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def setup(self):
        super().setup()
        self.server.owner.connections.add(self.connection)

    def finish(self):
        self.server.owner.connections.discard(self.connection)
        super().finish()

    def log_message(self, *values):
        pass

    def answer(self, code, content):
        body = content if isinstance(content, bytes) else json.dumps(content).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/octet-stream" if isinstance(content, bytes) else "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def refuse(self, code, message):
        self.answer(code, {"error": {"code": code, "message": message, "traceback": ""}})

    def do_GET(self):
        self.serve("GET")

    def do_POST(self):
        self.serve("POST")

    def serve(self, method):
        owner = self.server.owner
        printer = owner.printer
        length = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(length) if length else b""
        printer.requests.append((method, self.path))
        if owner.delay > 0:
            time.sleep(owner.delay)

        address = urllib.parse.urlsplit(self.path)
        path = urllib.parse.unquote(address.path)
        try:
            code, content = self.find_answer(method, path, address.query, body, printer)
        except GCodeError as error:
            code = 400
            message = {"error": "WebRequestError", "message": str(error)}
            content = {"error": {"code": 400, "message": str(message), "traceback": ""}}
        for part in list(owner.lost_answers):
            if part in self.path:
                owner.lost_answers.remove(part)
                self.close_connection = True
                self.connection.shutdown(socket.SHUT_RDWR)
                return
        self.answer(code, content)

    def find_answer(self, method, path, query, body, printer):
        def fail(code, message):
            return code, {"error": {"code": code, "message": message, "traceback": ""}}

        if path.startswith("/printer/") and printer.klippy == "disconnected":
            return fail(503, "Klippy Host not connected")

        if (method, path) == ("GET", "/server/info"):
            state = "disconnected" if printer.klippy == "disconnected" else printer.klippy
            return 200, {"result": {
                "klippy_connected": state != "disconnected", "klippy_state": state, "moonraker_version": "v0.8.0-lab"}}
        if (method, path) == ("GET", "/printer/info"):
            return 200, {"result": {
                "state": printer.klippy, "state_message": printer.state_message, "hostname": printer.name,
                "software_version": "v0.12.0-lab"}}
        if (method, path) == ("GET", "/printer/gcode/help"):
            commands = KNOWN + (["SET_KINEMATIC_POSITION", "FORCE_MOVE"] if printer.can_declare_position else [])
            return 200, {"result": {name: "" for name in commands}}

        if (method, path) == ("GET", "/printer/objects/query"):
            known = printer.describe()
            status = {}
            for item in query.split("&"):
                name, _, fields = item.partition("=")
                name = urllib.parse.unquote(name)
                if name not in known:
                    continue
                wanted = urllib.parse.unquote(fields).split(",") if fields else list(known[name])
                status[name] = {field: known[name].get(field) for field in wanted}
            return 200, {"result": {"eventtime": time.time(), "status": status}}

        if (method, path) == ("POST", "/printer/gcode/script"):
            printer.run_script(json.loads(body)["script"])
            return 200, {"result": "ok"}
        if (method, path) == ("POST", "/printer/print/start"):
            # As in Moonraker, the arguments can be in the address or in the body
            name = urllib.parse.parse_qs(query)["filename"][0] if query else json.loads(body)["filename"]
            printer.run_script(f'SDCARD_PRINT_FILE FILENAME="{name}"')
            return 200, {"result": "ok"}
        for action, macro in (("pause", "PAUSE"), ("resume", "RESUME"), ("cancel", "CANCEL_PRINT")):
            if (method, path) == ("POST", f"/printer/print/{action}"):
                printer.run_script(macro)
                return 200, {"result": "ok"}
        if (method, path) == ("POST", "/printer/emergency_stop"):
            printer.commands.append("M112")
            printer.shutdown()
            return 200, {"result": "ok"}

        if (method, path) == ("POST", "/server/files/upload"):
            fields = read_form(self.headers["Content-Type"], body)
            filename, content = fields["file"]
            root = fields["root"][1].decode() if "root" in fields else "gcodes"
            if "checksum" in fields and fields["checksum"][1].decode() != hashlib.sha256(content).hexdigest():
                return fail(422, "File checksum mismatch")
            (printer.config if root == "config" else printer.gcodes)[filename] = content
            item = {"path": filename, "root": root, "size": len(content), "modified": time.time(), "permissions": "rw"}
            return 201, {"item": item, "print_started": False, "print_queued": False, "action": "create_file"}
        if method == "GET" and path.startswith("/server/files/config/"):
            name = path.rsplit("/", 1)[1]
            if name not in printer.config:
                return fail(404, f"File '{name}' does not exist")
            return 200, bytes(printer.config[name])
        return fail(404, f"Not Found: {path}")


class QuietServer(ThreadingHTTPServer):
    daemon_threads = True
    block_on_close = False

    def handle_error(self, request, client_address):
        pass  # The connection has been closed on purpose, or by the program


class PrinterServer:
    """The network of the printer: it can be cut and given back while the printer goes on."""

    def __init__(self, printer, port):
        self.printer = printer
        self.port = port
        self.delay = 0.0
        self.lost_answers = []   # Parts of address: the request is executed, its answer is lost
        self.connections = set()
        self._server = None
        self.start()

    def start(self):
        if self._server is not None:
            return
        server = QuietServer(("127.0.0.1", self.port), Handler)
        server.owner = self
        self._server = server
        threading.Thread(target=server.serve_forever, kwargs={"poll_interval": 0.05}, daemon=True).start()

    def close(self):
        server = self._server
        if server is None:
            return
        self._server = None
        server.shutdown()
        server.server_close()
        for connection in list(self.connections):
            try:
                connection.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            connection.close()
        self.connections.clear()
