"""Launch the WinForms settings fixture on a private, non-input desktop."""
from pathlib import Path
import subprocess
import sys
import uuid

import pywintypes
import win32con
import win32event
import win32process
import win32service

exe, app = [str(Path(path).resolve(strict=True)) for path in sys.argv[1:]]
info = win32process.STARTUPINFO()
info.lpDesktop = "FlyPin-Settings-" + uuid.uuid4().hex
desktop = win32service.CreateDesktop(info.lpDesktop, 0, win32con.MAXIMUM_ALLOWED, None)
try:
    process, thread, pid, _ = win32process.CreateProcess(
        exe, subprocess.list2cmdline([exe, app, "--dialog"]), None, None,
        False, 0, None, None, info)
    if win32event.WaitForSingleObject(process, 30000):
        win32process.TerminateProcess(process, 1)
        win32event.WaitForSingleObject(process, 5000)
        raise TimeoutError("Settings test did not finish")
    sys.exit(win32process.GetExitCodeProcess(process))
finally:
    desktop.CloseDesktop()
