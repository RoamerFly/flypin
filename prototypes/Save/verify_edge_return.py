"""Exercise the live pin's return-to-source menu with a real Edge fixture."""
import os
import ctypes as c
from pathlib import Path
import subprocess
import argparse
import tempfile
import time
import tkinter as tk
from ctypes import wintypes

from PIL import Image
from compare_edge_capture import cover
from verify_live_edge import source, title, u


def click_fixture(pid):
    # The borderless pin is topmost. Never click through another window.
    from verify_live_edge import visit
    matches = []

    @visit
    def check_handle(hwnd, _):
        owner = wintypes.DWORD()
        u.GetWindowThreadProcessId(hwnd, owner)
        if owner.value == pid and u.IsWindowVisible(hwnd) and title(hwnd) == "FlyPin 贴图 · 实时":
            matches.append(hwnd)
        return True

    u.EnumWindows(check_handle, 0)
    if len(matches) != 1:
        raise RuntimeError("Private pin unavailable")
    handle = matches[0]
    rect, saved, current = wintypes.RECT(), wintypes.POINT(), wintypes.POINT()
    if not u.GetWindowRect(handle, c.byref(rect)) or not u.GetCursorPos(c.byref(saved)):
        raise RuntimeError("Desktop unavailable")
    center = wintypes.POINT((rect.left + rect.right)//2, (rect.top + rect.bottom)//2)
    if u.WindowFromPoint(center) != handle or any(u.GetAsyncKeyState(k) & 0x8000 for k in (1, 2, 4)):
        raise RuntimeError("Pin not clickable")
    if not u.SetCursorPos(center.x, center.y):
        raise RuntimeError("Cursor unavailable")
    try:
        if (not u.GetCursorPos(c.byref(current)) or (current.x, current.y) != (center.x, center.y)
                or u.WindowFromPoint(current) != handle):
            raise RuntimeError("Pin moved")
        u.mouse_event(2, 0, 0, 0, 0)
        u.mouse_event(4, 0, 0, 0, 0)
        time.sleep(.2)
    finally:
        if u.GetCursorPos(c.byref(current)) and (current.x, current.y) == (center.x, center.y):
            u.SetCursorPos(saved.x, saved.y)
    if u.GetForegroundWindow() != handle:
        raise RuntimeError("Pin did not take focus")
    print("PASS pin foreground after native click")


def check(exe, root, window, token, directory, click):
    u.GetForegroundWindow.restype = wintypes.HWND
    u.ShowWindow(window, 6)
    time.sleep(.4)
    u.ShowWindow(window, 9)
    time.sleep(.9)
    sample = directory / "sample.png"
    output = directory / "results"
    Image.new("RGB", (32, 32)).save(sample)
    env = dict(os.environ, FLYPIN_LIVE_FIXTURE=token.removeprefix("FlyPin-Edge-"), FLYPIN_EDGE_RECOVERY="1")
    app = subprocess.Popen([exe, "--win-live-smoke", sample, output], env=env)
    try:
        deadline = time.monotonic() + 35
        while not (output / "ready").exists():
            if app.poll() is not None or time.monotonic() >= deadline:
                raise RuntimeError("Editor failed to open live pin")
            root.update()
            time.sleep(.05)
        cover(root, window)
        if " hidden" not in title(window) or u.GetForegroundWindow() == window:
            raise RuntimeError("UNTESTED Edge not in background")
        print("Edge hidden before pin command")
        if click:
            click_fixture(app.pid)
        (output / "focus").touch()
        focused = False
        previous = None
        while app.poll() is None and time.monotonic() < deadline:
            root.update()
            state = u.GetForegroundWindow() == window, " visible" in title(window)
            if previous != state:
                print("Edge foreground, page visible", state)
                previous = state
            if (output / "clicked").exists() and all(state):
                focused = True
            time.sleep(.05)
        if app.poll() != 0 or not focused:
            raise RuntimeError(f"Recovery failed, Edge foreground={focused}, editor status={app.poll()}")
        print("PASS original HWND foreground, pin 96x64 changed three times, action removed after freeze")
    finally:
        if app.poll() is None:
            app.kill()
            app.wait(timeout=5)
        if (output / "active").exists():
            print("Pin active before menu click", (output / "active").read_text())
        if (output / "failure.txt").exists():
            print((output / "failure.txt").read_text(encoding="utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("--click-pin", action="store_true", help="Click the test pin and restore cursor position")
    args = parser.parse_args()
    desktop = tk.Tk()
    desktop.withdraw()
    try:
        with source() as (window, token), tempfile.TemporaryDirectory(prefix="FlyPinReturn-") as folder:
            check(args.exe.resolve(strict=True), desktop, window, token, Path(folder), args.click_pin)
    finally:
        desktop.destroy()
