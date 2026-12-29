"""The program as it is published: not a copy of its sources, as in laboratory.py, but the very files of the zip, unchanged.

.NET can run something else before a program (DOTNET_STARTUP_HOOKS): PackageHook.cs gives this one another folder for what it
remembers, where the address of the simulated printer is already written, and then passes it the commands of the scenarios. It ends
the program before it begins if the address is another one, and later if it is about to connect to anything but this computer.
Whether .NET runs the hook, and whether the guard works, is checked first on a program that does nothing: `check_guard`.
"""

import ctypes
import os
import re
import shutil
import socket
import subprocess
import zipfile
from ctypes import wintypes
from pathlib import Path

import laboratory
from laboratory import lab, repository, run_quietly

package_lab = lab / "package"
program = package_lab / "program"
hook_folder = package_lab / "hook"
hook = hook_folder / "bin" / "Release" / "net8.0-windows" / "PackageHook.dll"

GUARD_WORKS = 97  # The same as in PackageHook.cs


def find_package():
    """The zip made by tools/make_release.py for the version written in the project."""
    project = (laboratory.program / "SparkXPenPlotter.csproj").read_text(encoding="utf-8-sig")
    version = re.search(r"<Version>([^<]+)</Version>", project).group(1)
    return repository / "bin" / "Release" / f"v{version}.zip"


def open_package(path):
    shutil.rmtree(program, ignore_errors=True)
    program.mkdir(parents=True)
    with zipfile.ZipFile(path) as package:
        package.extractall(program)


def build_hook():
    """Gives the errors of the compiler: none, when all is well."""
    here = Path(__file__).resolve().parent
    hook_folder.mkdir(parents=True, exist_ok=True)
    (lab / "Directory.Build.props").write_text("<Project />\n", encoding="utf-8")
    for name in ("Harness.cs", "PackageHook.cs"):
        shutil.copyfile(here / name, hook_folder / name)
    shutil.copyfile(here / "PackageHook.csproj.template", hook_folder / "PackageHook.csproj")
    library = program / "SparkXPenPlotter.dll"
    code, output = run_quietly(["dotnet", "build", "-c", "Release", "-nologo", "-v", "m", f"-p:Program={library}"], hook_folder, 400)
    problems = sorted({line.strip() for line in output.splitlines() if " error " in line or ": error" in line})
    return problems or ([output[-1500:]] if code != 0 else [])


def check_guard():
    """On a program that does nothing: the hook has to run before it, and to end it before a connection that leaves 127.0.0.1.
    Gives whether it is so, and what has happened."""
    with socket.socket() as listener:
        listener.bind(("127.0.0.2", 0))
        listener.listen()
        environment = {**os.environ, "DOTNET_STARTUP_HOOKS": str(hook), "LAB_PROBE": str(listener.getsockname()[1])}
        done = subprocess.run(
            [str(hook.with_suffix(".exe"))], env=environment, capture_output=True, text=True, timeout=60,
            creationflags=subprocess.CREATE_NO_WINDOW)
        listener.settimeout(0.5)
        try:
            listener.accept()[0].close()
            is_silent = False
        except TimeoutError:
            is_silent = True
    is_right = done.returncode == GUARD_WORKS and "ConnectStart" in done.stdout and is_silent
    heard = "nessuna connessione" if is_silent else "UNA CONNESSIONE È PARTITA"
    return is_right, f"uscita {done.returncode}, {heard}. {done.stdout.strip()} {done.stderr.strip()}"


def is_program_open():
    """The published program opens one window at a time, whoever has started it: the one of the user must not be disturbed."""
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.OpenEventW.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR]
    kernel32.OpenEventW.restype = wintypes.HANDLE
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
    synchronize = 0x00100000
    handle = kernel32.OpenEventW(synchronize, False, "SparkXPenPlotter")
    if handle:
        kernel32.CloseHandle(handle)
    return bool(handle)


def prepare(path):
    """From here on the scenarios use the published program. Gives the reason why it cannot be done, or None."""
    if not path.exists():
        return f"{path} non c'è: si fa con tools/make_release.py"
    if is_program_open():
        return "SparkX Pen Plotter Studio è aperto: chiudilo e riprova"

    open_package(path)
    problems = build_hook()
    if problems:
        return "\n".join(problems)
    is_guarded, answer = check_guard()
    if not is_guarded:
        return f"la protezione della rete non funziona, il programma non viene avviato: {answer}"

    os.environ["DOTNET_STARTUP_HOOKS"] = str(hook)
    laboratory.exe = program / "SparkXPenPlotter.exe"
    laboratory.is_published = True
    return None
