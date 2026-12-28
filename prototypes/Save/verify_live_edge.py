"""Verify FlyPin's Windows worker against a temporary Edge app on an interactive desktop."""
import argparse
import ctypes as c
from ctypes import wintypes as w
from contextlib import contextmanager
import json
import os
from pathlib import Path
import struct
import subprocess
import tempfile
import threading
import time
import tkinter as tk
import uuid

from PIL import Image

u = c.WinDLL("user32", use_last_error=True)
u.SetProcessDpiAwarenessContext(c.c_void_p(-4))
visit = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
u.GetWindowTextW.argtypes = [w.HWND, w.LPWSTR, c.c_int]
u.GetWindowThreadProcessId.argtypes = [w.HWND, c.POINTER(w.DWORD)]
u.GetWindowRect.argtypes = [w.HWND, c.POINTER(w.RECT)]
u.SetWindowPos.argtypes = [w.HWND, w.HWND, c.c_int, c.c_int, c.c_int, c.c_int, w.UINT]
u.ShowWindow.argtypes = [w.HWND, c.c_int]
u.IsIconic.argtypes = [w.HWND]
u.IsWindowVisible.argtypes = [w.HWND]
u.PostMessageW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
u.WindowFromPoint.argtypes = [w.POINT]
u.WindowFromPoint.restype = w.HWND

PAGE = """<!doctype html><meta charset=utf-8><title>TOKEN</title>
<style>*{margin:0}canvas{display:block;width:100vw;height:100vh}</style>
<canvas width=640 height=400></canvas>
<script>
let canvas = document.querySelector('canvas');
let gl = canvas.getContext('webgl2', {preserveDrawingBuffer:true});
let ctx = gl ? null : canvas.getContext('2d');
let frame=0;
function draw() {
  let blue=++frame%2;
  if (gl) {
    gl.clearColor(0,1-blue,blue,1);
    gl.clear(gl.COLOR_BUFFER_BIT);
  } else {
    ctx.fillStyle=blue?'blue':'lime';
    ctx.fillRect(0,0,640,400);
  }
  document.title='TOKEN '+(gl?'WebGL2':'2D')+' '+frame+' '+document.visibilityState;
}
draw(); setInterval(draw,750);
</script>"""


def title(handle):
    buf = c.create_unicode_buffer(256)
    u.GetWindowTextW(handle, buf, len(buf))
    return buf.value


def find_window(pid, token):
    found = []

    @visit
    def check(handle, _):
        owner = w.DWORD()
        u.GetWindowThreadProcessId(handle, c.byref(owner))
        if owner.value == pid and u.IsWindowVisible(handle) and token + " " in title(handle):
            found.append(handle)
        return True

    u.EnumWindows(check, 0)
    if len(found) == 1:
        return found[0]


@contextmanager
def source(html=PAGE, video=None, software=False):
    edge = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft/Edge/Application/msedge.exe"
    token = "FlyPin-Edge-" + uuid.uuid4().hex
    with tempfile.TemporaryDirectory(prefix="FlyPinEdge-") as tmp:
        page = Path(tmp) / "source.html"
        if video is not None:
            import shutil
            shutil.copyfile(video, page.with_name("sample.mp4"))
        page.write_text(html.replace("TOKEN", token), encoding="utf-8")
        flags = ["--disable-accelerated-video-decode"] if software else []
        app = subprocess.Popen([edge, *flags, "--edge-skip-compat-layer-relaunch", "--no-first-run", "--no-default-browser-check",
                                "--disable-background-mode", "--user-data-dir=" + str(Path(tmp) / "profile"),
                                "--window-position=80,80", "--window-size=720,520", "--app=" + page.as_uri()])
        handle = None
        try:
            for _ in range(120):
                handle = find_window(app.pid, token)
                if handle and any(marker in title(handle) for marker in (" WebGL2 ", " 2D ", " H264 ")):
                    time.sleep(.75)
                    yield handle, token
                    return
                time.sleep(.1)
            raise RuntimeError("Dedicated Edge app did not become ready")
        finally:
            if handle and handle == find_window(app.pid, token):
                u.PostMessageW(handle, 0x10, 0, 0)
            try:
                app.wait(timeout=5)
            except subprocess.TimeoutExpired:
                app.terminate()
                app.wait(timeout=5)
            time.sleep(.5)


def send(proc, message):
    proc.stdin.write((message + "\n").encode())
    proc.stdin.flush()


@contextmanager
def worker(exe, token, minimized=False):
    proc = subprocess.Popen([exe, "--live-window-worker"], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    watchdog = threading.Timer(55, proc.kill)
    watchdog.start()
    try:
        size, = struct.unpack("<i", proc.stdout.read(4))
        if not 2 <= size <= 4194304:
            raise ValueError("Invalid list length")
        names = json.loads(proc.stdout.read(size))
        matches = [i for i, name in enumerate(names) if token in name]
        if len(matches) != (0 if minimized else 1):
            raise ValueError("Unexpected test window count")
        send(proc, "-1" if minimized else str(matches[0]))
        yield proc
    finally:
        watchdog.cancel()
        proc.stdin.close()
        try:
            proc.wait(timeout=3)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()
            raise
        finally:
            proc.stdout.close()


def frame(proc, request="frame"):
    send(proc, request)
    header = proc.stdout.read(8)
    if len(header) != 8:
        raise RuntimeError(f"Worker ended during {request}, status {proc.wait(timeout=3)}")
    width, height = struct.unpack("<ii", header)
    if min(width, height) < 1 or width * height > 32000000:
        raise ValueError("Invalid dimensions")
    data = proc.stdout.read(width * height * 4)
    return Image.frombytes("RGB", (width, height), data, "raw", "BGRX")


def changes(proc, request, root, handle, token, stage, corners=()):
    colors = []
    states = set()
    counters = set()
    end = time.monotonic() + 6
    while time.monotonic() < end:
        root.update()
        if any(u.WindowFromPoint(w.POINT(x, y)) != root.winfo_id() for x, y in corners):
            raise RuntimeError("Lost fixture coverage during " + stage)
        label = title(handle)
        if token not in label:
            raise RuntimeError("Target changed")
        state = "hidden" if " hidden" in label else "visible"
        if stage == "hidden" and state != "hidden":
            print("UNTESTED Edge left hidden state")
            return False
        states.add(state)
        fields = label.split(token, 1)[1].split()
        if len(fields) >= 2 and fields[1].isdigit():
            counters.add(int(fields[1]))
        crop = frame(proc, request)
        if crop.size != (96, 64):
            raise ValueError("Invalid crop")
        for color in ((0, 255, 0), (0, 0, 255)):
            if all(abs(bound - target) <= 12 for pair, target in zip(crop.getextrema(), color) for bound in pair):
                if not colors or colors[-1] != color:
                    colors.append(color)
        if len(colors) >= 4:
            print("PASS", stage, "96x64 three color transitions, page", sorted(states))
            return True
        time.sleep(.1)
    print("FAIL", stage, "last crop", crop.getextrema(), "page", sorted(states),
          "distinct page counters", len(counters), "color transitions", max(0, len(colors)-1))
    return False


def run(exe, root, handle, token, background):
    u.ShowWindow(handle, 6)
    time.sleep(.35)
    u.ShowWindow(handle, 9)
    if not u.SetWindowPos(handle, -1, 80, 80, 0, 0, 1):
        raise RuntimeError("Could not position fixture")
    time.sleep(1.4)
    rect = w.RECT()
    if not u.GetWindowRect(handle, c.byref(rect)):
        raise RuntimeError("Window disappeared")
    width, height = rect.right - rect.left, rect.bottom - rect.top
    print("Edge", width, height, "WebGL2" if "WebGL2" in title(handle) else "2D")
    request = f"area {width//2-48} {height//2-32} 96 64"
    with worker(exe, token) as proc:
        first = frame(proc)
        if first.size != (width, height):
            raise ValueError("Unexpected window dimensions")
        visible = changes(proc, request, root, handle, token, "visible")
        root.overrideredirect(True)
        root.configure(background="yellow")
        root.attributes("-topmost", True)
        root.geometry(f"{width-120}x{height+8}{rect.left-4:+}{rect.top-4:+}")
        root.deiconify()
        root.lift()
        root.update()
        time.sleep(1.5)
        selection = [(rect.left + width//2 + x, rect.top + height//2 + y)
                     for x in (-48, 47) for y in (-32, 31)]
        partial = changes(proc, request, root, handle, token, "covered selection", selection)
        root.geometry(f"{width+8}x{height+8}{rect.left-4:+}{rect.top-4:+}")
        root.update()
        time.sleep(1.5)
        corners = [(x, y) for x in (rect.left + 4, rect.right - 5)
                   for y in (rect.top + 4, rect.bottom - 5)]
        covered = changes(proc, request, root, handle, token, "fully covered", corners + selection)
        background_ok = True
        if background:
            root.withdraw()
            root.overrideredirect(False)
            root.title("FlyPin Edge test cover")
            root.attributes("-topmost", False)
            root.deiconify()
            root.update()
            if not u.SetWindowPos(handle, 1, 0, 0, 0, 0, 0x13):
                raise RuntimeError("Failed to move Edge to the background")
            for _ in range(50):
                root.update()
                if " hidden" in title(handle):
                    break
                time.sleep(.1)
            if " hidden" not in title(handle):
                print("UNTESTED Edge did not enter hidden state")
                background_ok = False
            else:
                background_ok = changes(proc, request, root, handle, token, "hidden")
        root.withdraw()
        root.update()
        u.SetWindowPos(handle, -1, 80, 80, 0, 0, 1)
        time.sleep(1.5)
        recovered = changes(proc, request, root, handle, token, "uncovered same worker")
        u.ShowWindow(handle, 6)
        time.sleep(.5)
        if not u.IsIconic(handle):
            raise RuntimeError("Edge did not minimize")
        send(proc, request)
        if proc.stdout.read(1) or proc.wait(timeout=4) != 3:
            raise RuntimeError("Unexpected frame or status after minimize")
        print("PASS minimize stops worker without pixels")
    with worker(exe, token, minimized=True) as proc:
        if proc.wait(timeout=4) != 0:
            raise RuntimeError("Unexpected picker response")
        print("PASS minimized source absent from picker")
    u.ShowWindow(handle, 9)
    time.sleep(1.6)
    if u.IsIconic(handle) or not u.GetWindowRect(handle, c.byref(rect)):
        raise RuntimeError("Edge did not restore")
    with worker(exe, token) as proc:
        width, height = frame(proc).size
        request = f"area {width//2-48} {height//2-32} 96 64"
        restored = changes(proc, request, root, handle, token, "restored and reselected")
    if not (visible and partial and covered and recovered and restored and background_ok):
        raise RuntimeError("Incomplete live window refresh")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("--background", action="store_true", help="Also require updates when Edge reports hidden")
    args = parser.parse_args()
    desktop = tk.Tk()
    desktop.withdraw()
    try:
        with source() as (window, key):
            run(args.exe.resolve(strict=True), desktop, window, key, args.background)
    finally:
        desktop.destroy()
