"""The laboratory: the program of the repository in a window nobody sees, against a printer that does not exist.

The sources are copied into obj\\lab, where a few calls are replaced (the dialogs of Windows, the browser, the sounds) and
where the address of the printer becomes 127.0.0.1. Nothing in here can reach a real printer: `check_isolation` stops the
build when an address or a search of the network has remained.
"""

import contextlib
import json
import queue
import shutil
import socket
import subprocess
import threading
import time
import traceback
import uuid
from pathlib import Path

import simulator
from hidden_desktop import HiddenProcess

repository = Path(__file__).resolve().parents[2]
program = repository / "src" / "SparkXPenPlotter"
samples = repository / "samples"
lab = repository / "obj" / "lab"
app_lab = lab / "app"
render_folder = lab / "render"
exe = app_lab / "bin" / "Release" / "net8.0-windows" / "SparkXPenPlotter.exe"

LAB_PORT = 17125
REAL_PRINTER = "192.168.78.50"  # The address the program proposes: in the laboratory it must not remain anywhere


# ---------------------------------------------------------------- the copy of the program

# What the program asks to Windows and nobody is there to answer: it is only noted down
REPLACEMENTS = [
    ("MessageBox.Show(", "Harness.ShowBox("),
    ("new OpenFileDialog", "new FakeOpenDialog"),
    ("new SaveFileDialog", "new FakeSaveDialog"),
    ("Process.Start(", "Harness.Start("),
    ("SystemSounds.Asterisk.Play()", 'Harness.Note("sound Asterisk")'),
    ("SystemSounds.Hand.Play()", 'Harness.Note("sound Hand")'),
    ("window.Activate();", 'Harness.Note("activate");'),
    ('"SparkXPenPlotter", out', "Harness.InstanceName, out"),
    ("_ = FlashWindowEx(ref call);", 'Harness.Note("flash");'),
    ("Clipboard.SetText(", "Harness.Copy("),
    ("SystemParameters.ClientAreaAnimation", "Harness.IsAnimated"),
]

# File, what is there, what replaces it: here nothing may be missing, or the laboratory is no longer isolated
ISOLATION = [
    ("App.xaml.cs", "MainWindow = new MainWindow(file);", "MainWindow = Harness.Prepare(new MainWindow(file));"),
    ("App.xaml.cs", "string? file = e.Args.Length > 0 ? Path.GetFullPath(e.Args[0]) : null;",
     "string? file = Harness.RequestedFile;"),
    ("Views/MainWindow.xaml.cs", "RestorePlacement(_saved.Window);",
     "Harness.MayFail(_saved.PrinterAddress);\n        RestorePlacement(_saved.Window);"),
    ("Services/Storage/DataFolder.cs",
     "Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)", "Harness.DataFolder"),
    ("Services/Storage/PreferencesStore.cs", f'"127.0.0.1:{LAB_PORT}"', "Harness.PrinterAddress"),
    ("Services/Storage/PreferencesStore.cs", "StartsWithWizard { get; init; } = true;",
     "StartsWithWizard { get; init; } = Harness.StartsWithWizard;"),
    ("Services/Printer/PrinterFinder.cs", "await Task.Run(FindPlaces, ct)", "Harness.FindPlaces()"),
    ("Services/Printer/PrinterFinder.cs", "NetworkInterface.GetAllNetworkInterfaces()", "Array.Empty<NetworkInterface>()"),
]


def is_source(path):
    return path.suffix in (".cs", ".xaml", ".csproj")


def redirect(content):
    """The address of the real printer becomes that of the simulated one."""
    return (content
            .replace(f"{REAL_PRINTER}:7125", f"127.0.0.1:{LAB_PORT}")
            .replace(REAL_PRINTER, f"127.0.0.1:{LAB_PORT}"))


def swap_once(content, old, new, where):
    if content.count(old) != 1:
        raise RuntimeError(f"{where}: {old!r} trovato {content.count(old)} volte invece di una")
    return content.replace(old, new)


def copy_program():
    """Copies the sources, changes what must be changed and removes the files that are no longer in the program."""
    wanted = set()
    for source in program.rglob("*"):
        if source.suffix in (".cs", ".xaml"):
            content = redirect(source.read_text(encoding="utf-8-sig"))
            if source.suffix == ".cs":
                for old, new in REPLACEMENTS:
                    content = content.replace(old, new)
            wanted.add(write_copy(source.relative_to(program), content))
        elif source.suffix in (".ico", ".png"):
            target = app_lab / source.relative_to(program)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, target)

    for place, old, new in ISOLATION:
        path = app_lab / place
        path.write_text(swap_once(path.read_text(encoding="utf-8"), old, new, place), encoding="utf-8")

    # On the hidden desktop Windows never gives the mouse to a window
    preview = app_lab / "Controls" / "PlotPreview.cs"
    content = preview.read_text(encoding="utf-8")
    content = content.replace("CaptureMouse()", "LabMouse.Capture(this)")
    content = content.replace("ReleaseMouseCapture()", "LabMouse.Release(this)")
    preview.write_text(content, encoding="utf-8")

    here = Path(__file__).resolve().parent
    wanted.add(write_copy(Path("Harness.cs"), (here / "Harness.cs").read_text(encoding="utf-8-sig")))
    project = (here / "Laboratory.csproj.template").read_text(encoding="utf-8-sig")
    wanted.add(write_copy(Path("SparkXPenPlotter.csproj"), project))
    # What is built in here does not follow the rules of the repository
    (lab / "Directory.Build.props").write_text("<Project />\n", encoding="utf-8")

    for old in list(app_lab.rglob("*")):
        if is_source(old) and is_ours(old) and old not in wanted:
            old.unlink()
    copy_samples()
    check_isolation()


def write_copy(relative, content):
    target = app_lab / relative
    target.parent.mkdir(parents=True, exist_ok=True)
    if not target.exists() or target.read_text(encoding="utf-8") != content:
        target.write_text(content, encoding="utf-8")
    return target


def is_ours(path):
    return not {"obj", "bin"} & set(path.relative_to(app_lab).parts)


def copy_samples():
    target = app_lab / "samples"
    if target.exists():
        shutil.rmtree(target)
    target.mkdir(parents=True)
    for sample in samples.iterdir():
        if sample.suffix in (".svg", ".dxf"):
            shutil.copy2(sample, target / sample.name)


def check_isolation():
    for path in app_lab.rglob("*"):
        if is_source(path) and is_ours(path):
            content = path.read_text(encoding="utf-8")
            for forbidden in (REAL_PRINTER, "GetAllNetworkInterfaces", "SpecialFolder.ApplicationData", "Clipboard.SetText"):
                if forbidden in content:
                    raise RuntimeError(f"il laboratorio non è isolato: {forbidden!r} in {path}")


def run_quietly(command, folder, timeout=300):
    done = subprocess.run(
        command,
        cwd=folder,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )
    return done.returncode, done.stdout + done.stderr


def build():
    """Copies and builds the program. Gives the errors and the warnings of the compiler: none, when all is well."""
    copy_program()
    code, output = run_quietly(["dotnet", "build", "-c", "Release", "-nologo", "-v", "m"], app_lab, 400)
    problems = []
    for line in output.splitlines():
        if (" error " in line or " warning " in line or ": error" in line) and line.strip() not in problems:
            problems.append(line.strip())
    if code != 0 and not problems:
        problems.append(output[-1500:])
    return problems


# ---------------------------------------------------------------- the window

open_windows = []
is_published = False  # See package.py: the program is the published one, which finds the address of the printer in its settings


class WindowDriver:
    """Starts the laboratory copy of the program and gives it commands through its standard input."""

    def __init__(self, data_folder=None, printer="127.0.0.1:1", preferences=None, name=None, file=None, is_guided=False):
        """`is_guided`: with nothing remembered it opens on the guided procedure, as the real one. Most of the scenarios are about
        the rest of the window."""
        self.data = Path(data_folder) if data_folder else lab / "data" / uuid.uuid4().hex[:10]
        self.settings_file = self.data / "SparkXPenPlotter" / "settings.json"
        self.settings_file.parent.mkdir(parents=True, exist_ok=True)
        if is_published and not self.settings_file.exists():
            preferences = {"PrinterAddress": printer, "StartsWithWizard": is_guided, **(preferences or {})}
        if preferences is not None:
            content = preferences if isinstance(preferences, str) else json.dumps(preferences)
            self.settings_file.write_text(content, encoding="utf-8")
        self.name = name or uuid.uuid4().hex
        variables = {
            "LAB_DATA": str(self.data), "LAB_PRINTER": printer, "LAB_NAME": self.name, "LAB_GUIDED": "1" if is_guided else "0"}
        if file is not None:
            variables["LAB_FILE"] = str(file)  # As when it is opened with the program
        self.process = HiddenProcess(exe, variables)
        self.lines = queue.Queue()
        self.lock = threading.Lock()
        self.transcript = []
        threading.Thread(target=self._read, daemon=True).start()
        self.owner = threading.get_ident()
        open_windows.append(self)

    def _read(self):
        try:
            for raw in self.process.stdout:
                self.lines.put(raw.decode("utf-8", "replace").rstrip("\r\n"))
        except (OSError, ValueError):
            pass
        self.lines.put(None)

    def do(self, *parts, timeout=60):
        with self.lock:
            command = "\t".join(str(part).replace("\\", "\\\\").replace("\n", "\\n") for part in parts)
            self.transcript.append(command)
            self.process.stdin.write((command + "\n").encode("utf-8"))
            try:
                line = self.lines.get(timeout=timeout)
            except queue.Empty:
                raise TimeoutError(f"nessuna risposta a {command!r}")
        if line is None or line == "app closed":  # The last thing it writes
            raise EOFError(f"il programma si è chiuso durante {command!r} (codice {self.process.poll()})")
        reply = line.replace("\\\\", "\0").replace("\\n", "\n").replace("\0", "\\")
        if reply.startswith("EXCEPTION"):
            raise RuntimeError(f"{command!r}: {reply}")
        return reply

    def expect_ok(self, *parts):
        reply = self.do(*parts)
        if reply != "ok":
            raise AssertionError(f"{parts}: {reply}")

    def press(self, name):
        self.expect_ok("press", name)

    def set(self, name, value):
        self.expect_ok("set", name, value)

    def state(self):
        reply = self.do("state")
        try:
            state = json.loads(reply)
        except ValueError:
            raise RuntimeError(f"lo stato non si legge: {reply[:600]!r}") from None
        for key in ("main", "message", "messageIcon", "messageAction", "question", "questionText"):
            state[key] = state[key] or ""
        return state

    def eval(self, path):
        return self.do("eval", path)

    def log(self):
        return self.do("log")

    def wait_until(self, condition, timeout=20, what=""):
        end = time.time() + timeout
        state = self.state()
        while not condition(state):
            if time.time() > end:
                raise TimeoutError(f"attesa scaduta ({what}): {json.dumps(state, ensure_ascii=False)[:900]}")
            time.sleep(0.05)
            state = self.state()
        return state

    def render(self, name, zoom=1):
        path = render_folder / f"{name}.png"
        path.parent.mkdir(parents=True, exist_ok=True)
        reply = self.do("render", path, zoom)
        assert path.exists(), reply
        return path

    def close(self):
        if self.process.poll() is None:
            try:
                self.process.stdin.close()
            except OSError:
                pass
            if self.process.wait(10) is None:
                self.process.kill()
                self.process.wait(5)
                return "ucciso"
        return self.process.poll()


def kill_windows():
    for window in open_windows:
        if window.process.poll() is None:
            window.process.kill()
    open_windows.clear()


# ---------------------------------------------------------------- printers

port_lock = threading.Lock()
next_port = [LAB_PORT + 100]


def take_port():
    with port_lock:
        while True:
            next_port[0] += 1
            with socket.socket() as probe:
                if probe.connect_ex(("127.0.0.1", next_port[0])) != 0:
                    return next_port[0]


def make_printer(speedup=60, **options):
    printer = simulator.SimulatedPrinter(speedup=speedup, **options)
    port = take_port()
    server = simulator.PrinterServer(printer, port)
    return printer, server, f"127.0.0.1:{port}"


class Checks:
    """Collects what is wrong in a scenario without stopping at the first problem."""

    def __init__(self, name):
        self.name = name
        self.count = 0
        self.failures = []
        self.notes = []

    def __call__(self, is_right, what):
        self.count += 1
        if not is_right:
            self.failures.append(what)
        return is_right

    def equal(self, actual, expected, what):
        return self(actual == expected, f"{what}: {actual!r} invece di {expected!r}")

    def contains(self, content, part, what):
        return self(part in (content or ""), f"{what}: {part!r} manca in {content!r}")

    def note(self, *values):
        self.notes.append(" ".join(str(value) for value in values))


@contextlib.contextmanager
def lab_window(preferences=None, speedup=60, printer_options=None, is_ready=True, **driver_options):
    printer, server, address = make_printer(speedup, **(printer_options or {}))
    window = None
    try:
        window = WindowDriver(printer=address, preferences=preferences, **driver_options)
        if is_ready:
            window.wait_until(lambda s: s["link"] == "Ready" and s["mode"] != "", 25, "collegamento")
        yield window, printer, server
    finally:
        if window is not None:
            window.close()
        server.close()


def is_quiet(state):
    """Nothing in progress. While a job is being started only a question to the user counts as a rest: the end of a short
    job is announced a moment after the last answer of the printer."""
    is_starting = state["preparing"].lower() == "true" and not state["question"]
    return state["activity"] == "null" and not state["waiting"] and not is_starting


def prepare_plotter(window):
    # The guide may still be on the first card, while the drawing is prepared
    window.do("open", "CardPrinter", "yes")
    window.wait_until(lambda s: "BtnPreparePlotter" in s["usable"], 30, "pulsante Prepara plotter")
    window.press("BtnPreparePlotter")
    window.wait_until(lambda s: s["question"] != "", 5, "domanda di preparazione")
    window.press("BtnConfirm")
    return window.wait_until(lambda s: s["mode"].startswith("Plotter") and is_quiet(s), 40, "modalità plotter")


def home(window):
    window.do("open", "CardPen", "yes")
    window.press("BtnHome")
    return window.wait_until(lambda s: is_quiet(s) and s["main"] != "Azzera assi", 40, "Home")


def lower_to_paper(window, printer, target=0.0):
    """Lowers the pen with the buttons until the tip is at the given height above the paper."""
    window.do("open", "CardPen", "yes")
    for _ in range(80):
        height = printer.height
        missing = height - target
        if missing <= 0.05:
            with printer.lock:
                printer.real[2] = target  # The steps are of 0.1 mm, and the paper is where the last one ends
            return target
        step = "10 mm" if missing > 10.5 else "1 mm" if missing > 1.05 else "0,1 mm"
        window.press(f"Abbassa la penna di {step}")
        end = time.time() + 10
        while abs(printer.height - height) < 0.01:
            if time.time() > end:
                raise TimeoutError(f"la penna non scende da {height} mm: {window.state()}")
            time.sleep(0.02)
        window.wait_until(lambda s: s["activity"] == "null", 20, f"passo di {step}")
    raise TimeoutError(f"dopo 80 passi la penna è a {printer.height} mm")


def touch(window, printer, place="RdoTouchCenter", tip=None):
    """Registers the contact with the paper, after moving the tip where asked (as if the user had moved it)."""
    window.do("open", "CardPen", "yes")
    if tip is not None:
        printer.put_tip(*tip, printer.height)
        time.sleep(1.2)
    lower_to_paper(window, printer)
    window.press(place)
    window.press("BtnRegisterContact")
    end = time.time() + 20
    while True:
        state = window.state()
        if state["question"] != "":
            window.press("BtnConfirm")
        elif is_quiet(state) and window.eval("_session.Contact") not in ("null", ""):
            return state
        if time.time() > end:
            raise TimeoutError(f"contatto non registrato: {state}")
        time.sleep(0.05)


def get_ready(window, printer, **options):
    if not window.state()["mode"].startswith("Plotter"):
        prepare_plotter(window)
    home(window)
    return touch(window, printer, **options)


def start_drawing(window):
    window.press("BtnMain")
    window.wait_until(lambda s: s["question"] != "", 10, "domanda prima del disegno")
    question = window.state()["questionText"]
    window.press("BtnConfirm")
    return question


BAD_WORDS = ("CRUSH", "DRAGGED", "HEATS", "ERROR", "SKIPPED")


def bad_events(printer):
    return [event for event in printer.events if any(word in str(event).upper() for word in BAD_WORDS)]


# ---------------------------------------------------------------- the scenarios

class Outcome:
    """What a scenario has found."""

    def __init__(self, name):
        self.name = name
        self.checks = Checks(name)
        self.seconds = 0.0
        self.is_finished = False

    @property
    def is_right(self):
        return self.is_finished and not self.checks.failures

    def describe(self):
        verdict = "ok" if self.is_right else "DIFETTI" if self.is_finished else "NON FINITO"
        lines = [f"[{verdict}] {self.name}: {self.checks.count} controlli, {self.seconds:.0f} s"]
        lines += [f"     nota: {note[:1500]}" for note in self.checks.notes]
        lines += [f"     DIFETTO: {failure[:2200]}" for failure in self.checks.failures]
        return "\n".join(lines)


def run_scenarios(scenarios, parallel=4, limit=300, report=print):
    """Runs the scenarios, `parallel` at a time, each in a thread of its own. When one takes longer than `limit` seconds its
    windows are closed: it ends there, with an error that says so."""
    waiting = queue.Queue()
    outcomes = [Outcome(scenario.__name__) for scenario in scenarios]
    for outcome, scenario in zip(outcomes, scenarios):
        waiting.put((outcome, scenario))

    def work():
        while True:
            try:
                outcome, scenario = waiting.get_nowait()
            except queue.Empty:
                return

            begin = time.time()
            owner = threading.get_ident()
            guard = threading.Timer(limit, close_windows_of, [owner])
            guard.daemon = True
            guard.start()
            try:
                scenario(outcome.checks)
            except BaseException:
                outcome.checks.failures.append(traceback.format_exc()[-1800:])
            guard.cancel()
            close_windows_of(owner)
            outcome.seconds = time.time() - begin
            outcome.is_finished = True
            report(outcome.describe())

    workers = [threading.Thread(target=work, daemon=True) for _ in range(max(1, parallel))]
    for worker in workers:
        worker.start()
    for worker in workers:
        worker.join()
    return outcomes


def close_windows_of(owner):
    for window in list(open_windows):
        if window.owner == owner:
            if window.process.poll() is None:
                window.process.kill()
            open_windows.remove(window)
