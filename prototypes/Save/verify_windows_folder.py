"""Exercise the Windows shell folder picker on a disposable, non-input desktop.

Requires pywin32 and Pillow. No desktop switch, global input or clipboard.
Pass the self-contained win-x64 publish directory as the only argument.
"""

import ctypes
import shutil
import sys
import tempfile
import time
import uuid
import xml.etree.ElementTree as ET
from pathlib import Path

import pywintypes
import win32api
import win32con as con
import win32event as evt
import win32gui as gui
import win32process as proc
import win32service as svc
from PIL import Image

if not __debug__ or len(sys.argv) != 2:
    sys.exit("Expected a self-contained Windows directory with assertions enabled")
name = "FlyPin-" + uuid.uuid4().hex
desk = svc.CreateDesktop(name, 0, con.MAXIMUM_ALLOWED, None)
si = proc.STARTUPINFO()
si.lpDesktop = name
ctypes.windll.user32.SetProcessDPIAware()


def windows():
    found = []

    def check(h, _):
        if proc.GetWindowThreadProcessId(h)[1] == pid and gui.IsWindowVisible(h):
            found.append(
                (h, gui.GetClassName(h), gui.GetWindowText(h), gui.GetClientRect(h))
            )
        return True

    try:
        handles = desk.EnumDesktopWindows()
    except pywintypes.error as ex:
        if ex.winerror != 0:
            raise
        handles = []
    for hwnd in handles:
        check(hwnd, None)
    return found


def wait_for(title):
    for _ in range(65):
        for h, cls, text, rect in windows():
            if title in text:
                print("window", cls, text, rect)
                return h
        time.sleep(0.12)
    raise RuntimeError(windows())


def click(hwnd, dx, dy):
    _, _, w, h = gui.GetClientRect(hwnd)
    point = win32api.MAKELONG(int(w - dx * w / 1030), int(dy * h / 660))
    for msg in [con.WM_MOUSEMOVE, con.WM_LBUTTONDOWN, con.WM_LBUTTONUP]:
        gui.PostMessage(hwnd, msg, int(msg == con.WM_LBUTTONDOWN), point)
        time.sleep(0.16)


with tempfile.TemporaryDirectory(prefix="FlyPin-picker-") as path:
    root = Path(path)
    app = root / "便携 程序"
    shutil.copytree(sys.argv[1], app, ignore=shutil.ignore_patterns("env"))
    data = app / "env/data"
    target = data / "保存 图片 #1"
    target.mkdir(parents=True)
    config = data / "image-save.xml"
    config.write_text(
        "<ImageSaveHistory><LastFolder>env/data/保存 图片 #1 </LastFolder><LastFormat>.jpg</LastFormat></ImageSaveHistory>",
        encoding="utf-8",
    )
    sample = root / "sample.png"
    Image.new("RGB", (123, 87), "teal").save(sample)
    exe = app / "FlyPin.Save.exe"
    alternate = data / "切换后 图片 %23"
    alternate.mkdir()
    original = config.read_bytes()

    def choose(expected, button, change=None):
        click(editor, 55, 115)
        dialog = wait_for("选择保存目录")
        assert gui.GetClassName(dialog) == "#32770"
        time.sleep(0.7)
        addresses = []

        def inspect(h, _):
            if gui.GetClassName(h) == "ToolbarWindow32" and gui.GetDlgCtrlID(h) == 1001:
                addresses.append(gui.GetWindowText(h))
            return True

        gui.EnumChildWindows(dialog, inspect, None)
        assert any(a.endswith(str(expected)) for a in addresses), addresses
        if change:
            gui.SendMessage(
                gui.GetDlgItem(dialog, 1152), con.WM_SETTEXT, 0, str(change)
            )
            time.sleep(0.4)
        control = gui.GetDlgItem(dialog, button)
        assert gui.IsWindowEnabled(control)
        gui.PostMessage(control, con.BM_CLICK, 0, 0)
        for _ in range(60):
            if not gui.IsWindow(dialog):
                break
            time.sleep(0.1)
        assert not gui.IsWindow(dialog)
        time.sleep(0.5)
        assert gui.IsWindowEnabled(editor)
        print(
            "PASS shell path",
            expected.name,
            "cancel" if button == 2 else "change" if change else "confirm",
        )

    for turn in range(3):
        if turn == 2:
            previous = app
            app = app.rename(root / "移动后的 FlyPin")
            data = app / "env/data"
            exe = app / exe.name
            target = data / target.name
            alternate = data / alternate.name
            config = data / config.name
        process, thread, pid, tid = proc.CreateProcess(
            str(exe), f'"{exe}" "{sample}"', None, None, False, 0, None, str(root), si
        )
        try:
            editor = wait_for("保存图片")
            time.sleep(0.8)
            if not turn:
                choose(target, 2)
                assert config.read_bytes() == original
                choose(target, 1, alternate)
                assert config.read_bytes() == original
            else:
                choose(alternate, 1)
            click(editor, 150, 620)
            time.sleep(0.8)
            assert not list(target.iterdir())
            assert ET.parse(config).findtext("LastFolder") == "env/data/切换后 图片 %23"
            photos = list(alternate.glob("FlyPin_*.jpg"))
            assert len(photos) == turn + 1
            for photo in photos:
                with Image.open(photo) as image:
                    assert image.size == (123, 87) and image.format == "JPEG"
                    assert all(
                        abs(a - b) <= 4
                        for a, b in zip(image.getpixel((50, 35)), (0, 128, 128))
                    )
            gui.PostMessage(editor, con.WM_CLOSE, 0, 0)
            assert evt.WaitForSingleObject(process, 5000) == 0
            assert proc.GetExitCodeProcess(process) == 0
        finally:
            if evt.WaitForSingleObject(process, 0) != 0:
                proc.TerminateProcess(process, 1)
                evt.WaitForSingleObject(process, 3000)
            thread.Close()
            process.Close()
    assert not previous.exists()
    print("PASS remembered Windows folder, portable move and three JPEG exports")
