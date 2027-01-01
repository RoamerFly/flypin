"""Isolated portable relaunch across a disappearing drive letter on hosted Windows."""
import contextlib
import ctypes
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

import pywintypes
import win32con
import win32event
import win32gui
import win32process
import win32service


def probe(app, picture, expect_resident):
    exe = app / "FlyPin.exe"
    name = "FlyPin-" + uuid.uuid4().hex
    desktop = win32service.CreateDesktop(name, 0, win32con.MAXIMUM_ALLOWED, None)
    startup = win32process.STARTUPINFO()
    startup.lpDesktop = name
    env = {k:v for k,v in os.environ.items() if not k.upper().startswith(("DOTNET_", "FLYPIN_", "NUGET_", "NODE_"))}
    env["PATH"] = os.environ["SystemRoot"] + r"\System32"
    proc, thread, pid, _ = win32process.CreateProcess(str(exe), subprocess.list2cmdline([str(exe), str(picture)]),
        None, None, False, 0x400, env, str(app), startup)
    try:
        deadline = time.monotonic()+30
        while time.monotonic()<deadline:
            assert win32event.WaitForSingleObject(proc, 0)!=0, win32process.GetExitCodeProcess(proc)
            try:
                # EnumDesktopWindows can return zero for an empty desktop
                # without setting last error. Clear any prior filesystem status.
                ctypes.windll.kernel32.SetLastError(0)
                handles = desktop.EnumDesktopWindows()
            except pywintypes.error as error:
                if error.winerror:
                    raise
                handles = []
            windows = [h for h in handles if win32process.GetWindowThreadProcessId(h)[1]==pid
                       and win32gui.IsWindowVisible(h) and win32gui.GetWindowText(h)=="FlyPin · 截图与复拍"]
            if windows:
                break
            time.sleep(.2)
        assert len(windows)==1, windows
        time.sleep(1.2)
        window, = windows
        loaded = [Path(win32process.GetModuleFileNameEx(proc,m)) for m in win32process.EnumProcessModules(proc)]
        for file in ("FlyPin.exe","coreclr.dll","libSkiaSharp.dll"):
            paths = [p for p in loaded if p.name.lower()==file.lower()]
            assert len(paths)==1 and paths[0].samefile(app/file), (file,paths)
        win32gui.PostMessage(window, win32con.WM_CLOSE, 0, 0)
        if expect_resident:
            time.sleep(2)
            assert win32event.WaitForSingleObject(proc,0)!=0 and not win32gui.IsWindowVisible(window)
        else:
            assert win32event.WaitForSingleObject(proc,12000)==0 and win32process.GetExitCodeProcess(proc)==0
        print(f"::notice title=Drive profile::{app.drive} PID {pid} private workbench, packaged EXE/CoreCLR/Skia, resident after close={expect_resident}")
    finally:
        if win32event.WaitForSingleObject(proc, 0)!=0:
            win32process.TerminateProcess(proc, 1)
            assert win32event.WaitForSingleObject(proc,5000)==0
        thread.Close()
        proc.Close()
        del desktop


@contextlib.contextmanager
def volume(folder, drive):
    tool = Path(os.environ["SystemRoot"])/"System32/subst.exe"
    root = Path(drive+"/")
    assert not root.exists()
    subprocess.run([tool,drive,folder], check=True, timeout=8)
    try:
        assert root.samefile(folder)
        yield root
    finally:
        if root.samefile(folder):
            subprocess.run([tool,drive,"/D"], check=True, timeout=8)
    assert not root.exists()


if __name__=="__main__":
    if not (__debug__ and os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
            and os.getenv("RUNNER_OS")=="Windows" and sys.getwindowsversion().product_type==3):
        raise RuntimeError("Requires a GitHub hosted Windows Server runner")
    app = Path(sys.argv[1]).resolve(strict=True)
    assert app.parent.parent==Path(os.environ["RUNNER_TEMP"]).resolve() and app.parent.name.startswith("portable-")
    media = app.parent/"移动 卷"
    media.mkdir()
    package = media/app.name
    app.rename(package)
    mask = ctypes.windll.kernel32.GetLogicalDrives()
    first, second = [chr(65+i)+":" for i in range(25,7,-1) if not mask & (1<<i)][:2]
    with volume(media, first) as root:
        base = root/app.name
        profile = base/"env/data"
        profile.mkdir()
        sample = profile/"已有 图片.png"
        original = Path("assets/flypin.png").read_bytes()
        sample.write_bytes(original)
        flag = profile/"close-to-tray"
        flag.write_bytes(b"0")
        probe(base,sample,False)
        assert flag.read_bytes()==b"0" and sample.read_bytes()==original
    assert not sample.exists() and not app.exists()
    with volume(media, second) as root:
        base = root/app.name
        profile = base/"env/data"
        flag = profile/"close-to-tray"
        sample = profile/"已有 图片.png"
        assert flag.read_bytes()==b"0" and sample.read_bytes()==original
        probe(base,sample,False)
        flag.write_bytes(b"1")
        probe(base,sample,True)
        assert flag.read_bytes()==b"1" and sample.read_bytes()==original and not (root/"env").exists()
    print(f"::notice title=Drive remap::{first} gone, {second} gone, same image {hashlib.sha256(original).hexdigest()}, no physical unplug")
