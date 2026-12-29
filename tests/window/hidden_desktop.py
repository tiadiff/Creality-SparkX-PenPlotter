"""A process whose windows open on a desktop nobody sees: they never cover the work of whoever is at the computer,
and never take the keyboard from him."""

import ctypes
import msvcrt
import os
import threading
from ctypes import wintypes
from pathlib import Path

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
user32 = ctypes.WinDLL("user32", use_last_error=True)

user32.CreateDesktopW.argtypes = [
    wintypes.LPCWSTR, wintypes.LPCWSTR, ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
user32.CreateDesktopW.restype = wintypes.HANDLE


class StartupInfo(ctypes.Structure):
    _fields_ = [
        ("cb", wintypes.DWORD),
        ("lpReserved", wintypes.LPWSTR),
        ("lpDesktop", wintypes.LPWSTR),
        ("lpTitle", wintypes.LPWSTR),
        ("dwX", wintypes.DWORD),
        ("dwY", wintypes.DWORD),
        ("dwXSize", wintypes.DWORD),
        ("dwYSize", wintypes.DWORD),
        ("dwXCountChars", wintypes.DWORD),
        ("dwYCountChars", wintypes.DWORD),
        ("dwFillAttribute", wintypes.DWORD),
        ("dwFlags", wintypes.DWORD),
        ("wShowWindow", wintypes.WORD),
        ("cbReserved2", wintypes.WORD),
        ("lpReserved2", ctypes.c_void_p),
        ("hStdInput", wintypes.HANDLE),
        ("hStdOutput", wintypes.HANDLE),
        ("hStdError", wintypes.HANDLE),
    ]


class ProcessInformation(ctypes.Structure):
    _fields_ = [
        ("hProcess", wintypes.HANDLE),
        ("hThread", wintypes.HANDLE),
        ("dwProcessId", wintypes.DWORD),
        ("dwThreadId", wintypes.DWORD),
    ]


kernel32.GetCurrentProcess.restype = wintypes.HANDLE
kernel32.DuplicateHandle.argtypes = [
    wintypes.HANDLE, wintypes.HANDLE, wintypes.HANDLE, ctypes.POINTER(wintypes.HANDLE),
    wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
kernel32.CreateProcessW.argtypes = [
    wintypes.LPCWSTR, wintypes.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, wintypes.BOOL, wintypes.DWORD,
    ctypes.c_void_p, wintypes.LPCWSTR, ctypes.POINTER(StartupInfo), ctypes.POINTER(ProcessInformation)]
kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
kernel32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
kernel32.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
kernel32.TerminateProcess.argtypes = [wintypes.HANDLE, wintypes.UINT]

DESKTOP_NAME = "SparkXLab"
hidden_desktop = user32.CreateDesktopW(DESKTOP_NAME, None, None, 0, 0x10000000, None)
assert hidden_desktop, ctypes.get_last_error()
process_lock = threading.Lock()


class HiddenProcess:
    """A program whose windows open on a separate desktop: they never appear to the user nor take his keyboard."""

    def __init__(self, path, environment=None):
        with process_lock:
            child_in, parent_out = os.pipe()
            parent_in, child_out = os.pipe()
            input_handle = self._inheritable(child_in)
            output_handle = self._inheritable(child_out)

            startup = StartupInfo()
            startup.cb = ctypes.sizeof(startup)
            startup.lpDesktop = f"WinSta0\\{DESKTOP_NAME}"
            startup.dwFlags = 0x100
            startup.hStdInput = input_handle
            startup.hStdOutput = output_handle
            startup.hStdError = output_handle

            values = {**os.environ, **(environment or {})}
            block = "".join(f"{key}={value}\0" for key, value in sorted(values.items())) + "\0"
            buffer = ctypes.create_unicode_buffer(block, len(block) + 1)
            information = ProcessInformation()
            command = ctypes.create_unicode_buffer(f'"{path}"')
            is_started = kernel32.CreateProcessW(
                str(path), command, None, None, True, 0x400 | 0x8000000, buffer, str(Path(path).parent),
                ctypes.byref(startup), ctypes.byref(information))
            error = ctypes.get_last_error()
            kernel32.CloseHandle(input_handle)
            kernel32.CloseHandle(output_handle)
            os.close(child_in)
            os.close(child_out)
            assert is_started, f"CreateProcess: {error}"

        kernel32.CloseHandle(information.hThread)
        self.handle = information.hProcess
        self.pid = information.dwProcessId
        self.stdin = os.fdopen(parent_out, "wb", 0)
        self.stdout = os.fdopen(parent_in, "rb")

    @staticmethod
    def _inheritable(descriptor):
        source = msvcrt.get_osfhandle(descriptor)
        copy = wintypes.HANDLE()
        current = kernel32.GetCurrentProcess()
        assert kernel32.DuplicateHandle(current, source, current, ctypes.byref(copy), 0, True, 2)
        return copy

    def poll(self):
        code = wintypes.DWORD()
        kernel32.GetExitCodeProcess(self.handle, ctypes.byref(code))
        return None if code.value == 259 else code.value

    def wait(self, timeout):
        kernel32.WaitForSingleObject(self.handle, int(timeout * 1000))
        return self.poll()

    def kill(self):
        kernel32.TerminateProcess(self.handle, 9)
