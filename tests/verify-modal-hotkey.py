"""Exercise a copy of the WinForms build on a disposable non-input Windows desktop."""
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tempfile
import uuid
import pywintypes
import win32con
import win32event
import win32process
import win32service

app = Path(sys.argv[1]).resolve(strict=True)
tests = Path(__file__).resolve().parent
compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
with tempfile.TemporaryDirectory(prefix="FlyPin 弹窗 ") as tmp:
    root = Path(tmp)
    shutil.copyfile(app, root / "FlyPin.exe")
    exe = root / "ModalCheck.exe"
    subprocess.run([compiler, "/nologo", "/platform:x64", "/codepage:65001", "/r:System.Drawing.dll",
                    "/r:System.Windows.Forms.dll", "/out:" + str(exe), tests / "ModalHotkeySmoke.cs"], check=True)
    info = win32process.STARTUPINFO()
    info.lpDesktop = "FlyPin-Modal-" + uuid.uuid4().hex
    desk = win32service.CreateDesktop(info.lpDesktop, 0, win32con.MAXIMUM_ALLOWED, None)
    try:
        process, thread, pid, _ = win32process.CreateProcess(
            str(exe), subprocess.list2cmdline([exe, *sys.argv[2:]]), None, None, False, 0, None, str(root), info)
        if win32event.WaitForSingleObject(process, 18000):
            win32process.TerminateProcess(process, 1)
            win32event.WaitForSingleObject(process, 5000)
            raise TimeoutError("Private desktop test timed out")
        sys.exit(win32process.GetExitCodeProcess(process))
    finally:
        desk.CloseDesktop()
