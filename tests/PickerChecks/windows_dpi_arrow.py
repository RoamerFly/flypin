"""Hosted Windows F01-14. No registry changes, DPI overrides or unlisted display modes."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import subprocess as sp
import sys
import threading
import time


if not (sys.platform == "win32" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
        and os.getenv("GITHUB_RUN_ID", "").isdigit() and sys.argv[1:] in ([], ["--measure"])):
    raise RuntimeError("Only a disposable hosted Windows Actions job is allowed")

root = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
worker = root / "flypin-dpi-worker"
measure = sys.argv[1:] == ["--measure"]
if measure:
    if worker.resolve(strict=True) != worker:
        raise RuntimeError("Missing isolated worker directory")
    os.environ["RUNNER_TEMP"] = str(worker)
sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_classic_input as win
from windows_classic_input import u, g, k, ptr, note, require, wait, settle, pid, events, focus, press, stage

win.log = root / "flypin-input-proof" / "checks.txt"
win.publish = root / "flypin-input-publish"
os.environ["RUNNER_TEMP"] = str(root)
u.GetThreadDpiAwarenessContext.restype = u.GetDC.restype = ptr


class Mode(c.Structure):
    # Public DEVMODEW layout. A driver may report a private tail as well.
    _fields_ = [("name", w.WCHAR*32), ("spec", w.WORD), ("driver", w.WORD),
                ("size", w.WORD), ("extra", w.WORD), ("fields", w.DWORD),
                ("settings", c.c_byte*16), ("print_fields", c.c_short*5),
                ("form", w.WCHAR*32), ("log_pixels", w.WORD),
                ("bpp", w.DWORD), ("width", w.DWORD), ("height", w.DWORD),
                ("flags", w.DWORD), ("hz", w.DWORD), ("tail", w.DWORD*8)]

    @property
    def key(self):
        return self.width, self.height, self.bpp, self.flags, self.hz

    @property
    def pixels(self):
        return self.width, self.height

    @property
    def high(self):
        return self.width >= 1920 and self.height >= 1080

    def __str__(self):
        return f"{self.width}x{self.height}/{self.bpp}bpp/{self.hz}Hz/flags={self.flags}"

    def public_mode(self):
        # Copy only EnumDisplaySettingsW's documented mode tuple. In
        # particular, never pass a private-data length without its bytes.
        dev = Mode(size=c.sizeof(Mode), extra=0, fields=0x7C0000)
        dev.width, dev.height, dev.bpp, dev.flags, dev.hz = self.key
        return dev


def mode(index, *, report=False):
    # Reserve bounded space for dmDriverExtra, keeping the total within
    # a WORD. Never interpret or forward private bytes into a mode change.
    buffer = c.create_string_buffer(0xfffc)
    for capacity in (c.sizeof(buffer) - c.sizeof(Mode), 0):
        dev = Mode.from_buffer(buffer)
        c.memset(c.byref(dev), 0, c.sizeof(dev))
        dev.size, dev.extra = c.sizeof(Mode), capacity
        if not u.EnumDisplaySettingsW(None, w.DWORD(index), c.byref(dev)):
            continue
        layout = f"dmSize={dev.size} dmDriverExtra={dev.extra}"
        if report:
            note(f"F01-14 {'current' if index == 0xffffffff else 'listed'} {layout}")
        require(Mode.hz.offset + c.sizeof(w.DWORD) <= dev.size <= c.sizeof(Mode)
                and dev.size + dev.extra <= c.sizeof(buffer) and dev.width and dev.height and dev.bpp,
                f"Invalid public display mode {layout}")
        return dev.public_mode()


def current():
    dev = mode(0xffffffff, report=True)  # ENUM_CURRENT_SETTINGS
    require(dev, "No active desktop mode")
    return dev


def listed():
    devices = {}
    for index in range(4096):
        dev = mode(index, report=index == 0)
        if not dev:
            return devices
        devices[dev.key] = dev
    raise RuntimeError("Unexpected display mode count")


def change(dev, *, test):
    # Pass only the five fields documented for EnumDisplaySettingsW.
    # CDS_TEST validates. Zero applies dynamically without persisting.
    request = dev.public_mode()
    return u.ChangeDisplaySettingsExW(None, c.byref(request), None, 2 if test else 0, None)


def matches(dev):
    active = mode(0xffffffff)
    return bool(active and active.key == dev.key and u.GetSystemMetrics(80) == 1
                and (u.GetSystemMetrics(0), u.GetSystemMetrics(1)) == dev.pixels)


def choose(original, modes):
    dimensions = sorted({d.pixels for d in modes.values()})
    note("F01-14 listed pixels=" + ",".join(f"{a}x{b}" for a, b in dimensions))
    if original.key not in modes or original.bpp != 32 or original.flags & 2:
        note("SKIP F01-14 original mode not among listed progressive 32-bit modes")
        return None
    if original.high:
        return original
    candidates = [d for d in modes.values() if d.high and d.bpp == original.bpp and d.flags == original.flags
                  and d.width >= original.width and d.height >= original.height]
    if not candidates:
        note("SKIP F01-14 no listed compatible mode at least 1920x1080, no input or display change")
        return None
    require(change(original, test=True) == 0, "Current mode did not pass the restoration preflight")
    for dev in sorted(candidates, key=lambda d: (d.width*d.height, d.hz == original.hz), reverse=True):
        status = change(dev, test=True)
        note(f"F01-14 CDS_TEST={status} mode={dev}")
        if status == 0:
            return dev
    note("SKIP F01-14 no candidate passed CDS_TEST, no input or display change")
    return None


def restore(original):
    # The UI worker is a separate process. Even its timeout, crash or hard
    # exit unwinds through this controller with its saved physical mode.
    for attempt in range(2):
        status = change(original, test=False)
        note(f"F01-14 restoration attempt={attempt+1} result={status} target={original}")
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and not matches(original):
            time.sleep(.1)
        if matches(original):
            break
    require(matches(original), "Original desktop mode not restored")
    note(f"F01-14 restored and verified {original}")


def controller():
    original = current()
    require(matches(original), "Desktop geometry inconsistent with the current mode")
    dpi = u.GetDpiForSystem()
    note(f"F01-14 hosted display initial={original} systemDPI={dpi} systemScale={dpi/96:.2f} "
         "no DPI override, no physical monitor claim")
    selected = choose(original, listed())
    if not selected:
        return
    require(matches(original), "Initial mode changed during the preflight")
    exe = win.publish / "FlyPin.Save.exe"
    require(exe.resolve(strict=True) == exe and not (win.publish / "env").exists()
            and all((win.publish / name).is_file() for name in ("FlyPin.Save.dll", "coreclr.dll", "hostfxr.dll")),
            "Expected a fresh isolated self-contained WindowsInputObserver build")
    worker.mkdir()
    switching = selected.key != original.key
    try:
        if switching:
            status = change(selected, test=False)
            require(status == 0, f"Temporary mode rejected after CDS_TEST, result={status}")
            wait(lambda: matches(selected), "temporary display geometry")
            settle(.8)
        require(matches(selected), "Unstable display before input test")
        note(f"F01-14 hosted desktop verified={current()} temporary={switching}")
        result = sp.run([sys.executable, "-I", "-B", "-X", "utf8", str(Path(__file__).resolve()), "--measure"],
                        stdin=sp.DEVNULL, timeout=130)
        require(result.returncode == 0, f"F01-14 measurement exit={result.returncode}")
        require(matches(selected), "Selected mode changed during observation")
    finally:
        if switching:
            restore(original)
    note(f"PASS F01-14 hosted desktop pixel mode {selected.pixels}, WASD and color sampling")


def read_pixel(owner, px, py):
    require(pid(owner) in (os.getpid(), win.process.pid) and u.WindowFromPoint(w.POINT(px, py)) == owner,
            "Refusing to sample outside the synthetic source or active picker")
    dc = u.GetDC(None)
    require(dc, "Display sampling unavailable")
    try:
        value = g.GetPixel(ptr(dc), px, py)
        require(value != -1, "Display point unavailable")
        return value & 255, (value >> 8) & 255, (value >> 16) & 255
    finally:
        u.ReleaseDC(None, ptr(dc))


def patch(origin, x, y):
    # Each neighbour has a distinct RGB. The source is the shared test
    # document, with a client origin at (32,32) in physical screen pixels.
    colors = {}
    offset = w.POINT()
    require(pid(origin) == os.getpid() and u.ClientToScreen(ptr(origin), c.byref(offset))
            and (offset.x, offset.y) == (32, 32), "Unverified source geometry")
    dc = u.GetDC(ptr(origin))
    require(dc, "No source DC")
    try:
        for dx in range(-2, 3):
            for dy in range(-2, 3):
                rgb = (97 + 31*dx, 115 + 37*dy, 227)
                colors[x+dx, y+dy] = rgb
                require(g.SetPixelV(ptr(dc), x+dx-32, y+dy-32, rgb[0] | rgb[1] << 8 | rgb[2] << 16),
                        "Cannot draw synthetic test pixel")
        g.GdiFlush()
    finally:
        u.ReleaseDC(ptr(origin), ptr(dc))
    settle(.15)
    for point, color in colors.items():
        require(read_pixel(origin, *point) == color, "Source pixel differs from test pattern")
    return colors


def pointer():
    point, physical = w.POINT(), w.POINT()
    require(u.GetCursorPos(c.byref(point)) and u.GetPhysicalCursorPos(c.byref(physical)),
            "Cannot read cursor position")
    require((point.x, point.y) == (physical.x, physical.y), "Logical cursor differs from physical cursor")
    return point.x, point.y


def color_copied(before, text):
    if u.GetClipboardSequenceNumber() == before or pid(u.GetClipboardOwner()) != win.process.pid:
        return False
    if not u.OpenClipboard(None):
        return False
    try:
        require(pid(u.GetClipboardOwner()) == win.process.pid, "Clipboard owner changed")
        data = u.GetClipboardData(13)  # CF_UNICODETEXT
        if not data:
            return False
        require(k.GlobalSize(ptr(data)) >= 16, "Missing HEX color")
        address = k.GlobalLock(ptr(data))
        require(address, "Cannot lock color text")
        try:
            require(c.wstring_at(address, 8) == text + "\0", "Clipboard differs from the physical source color")
            return True
        finally:
            k.GlobalUnlock(ptr(data))
    finally:
        u.CloseClipboard()


def scenario(origin, back, sw, sh, command):
    active = current()
    require(active.high and active.pixels == (sw, sh) and matches(active), "Expected a high-resolution desktop")
    source_dpi = u.GetDpiForWindow(ptr(origin))
    require(source_dpi > 0, "Source DPI unavailable")
    x, y = (sw*3//25)*5, (sh*3//20)*5
    note(f"F01-14 sourceDPI={source_dpi} sourceScale={source_dpi/96:.2f} desktop={sw}x{sh} start={x},{y}")
    for key, dx, dy in (("W", 0, -1), ("A", -1, 0), ("S", 0, 1), ("D", 1, 0)):
        focus(origin)
        require(stage(None) and matches(active), "Unexpected window or mode before F1")
        require(u.WindowFromPoint(w.POINT(x-35, y-20)) == origin and u.SetCursorPos(x-35, y-20),
                "Cannot position pointer inside test source")
        colors = patch(origin, x, y)
        first, before = len(events()), u.GetClipboardSequenceNumber()
        press(origin, 0x70)
        host = wait(lambda: stage(win.picker_title), "foreground FlyPin selection", 14)
        wait(lambda: any(line.startswith("ready passive=False ") for line in events()[first:]),
             "active measured picker")
        settle(.25)
        focus(host)
        dpi = u.GetDpiForWindow(ptr(host))
        rect = w.RECT()
        require(u.GetWindowRect(ptr(host), c.byref(rect)), "Cannot read selection window geometry")
        note(f"F01-14 key={key} pickerDPI={dpi} pickerScale={dpi/96:.2f} "
             f"pickerBounds={rect.left},{rect.top},{rect.right},{rect.bottom}")
        require(dpi == source_dpi and (rect.left, rect.top, rect.right, rect.bottom) == (0, 0, sw, sh),
                "Picker and unscaled source desktop do not match")
        for px, py in ((x-40, y-30), (x, y)):
            focus(host)
            require(u.WindowFromPoint(w.POINT(px, py)) == host and u.SetCursorPos(px, py),
                    "Cannot approach the sample on the picker")
            settle(.12)
            require(pointer() == (px, py), "Initial pointer placement failed")
        wait(lambda: [s for s in events()[first:] if s.startswith("hover ")][-1:] == [f"hover {x},{y}"],
             "picker acknowledged the starting pixel")
        require(not any(u.GetAsyncKeyState(code) & 0x8000 for code in (1, 16, 17, 18)),
                "Unexpected mouse button or modifier before WASD")
        press(host, ord(key))
        settle(.25)
        focus(host)
        px, py = x + dx, y + dy
        actual = pointer()
        expected = colors[px, py]
        text = "#%02X%02X%02X" % expected
        note(f"F01-14 {key} physical={actual} expected={(px, py)} source={text}")
        require(actual == (px, py) and u.WindowFromPoint(w.POINT(px, py)) == host,
                "WASD did not move exactly one physical pixel")
        # RegionGuides.LensBounds at this interior point. The 113 DIP
        # magnifier is above and to the right, with an 11 DIP sample cell.
        lx, ly = px + round(74*dpi/96), py - round(65*dpi/96)
        require(read_pixel(host, lx, ly) != expected, "Source pattern unexpectedly visible before M")
        press(host, ord("M"))
        wait(lambda: read_pixel(host, lx, ly) == expected, "magnifier center matches the exact source pixel")
        require(pointer() == actual and u.GetClipboardSequenceNumber() == before, "Unexpected move or clipboard write")
        press(host, ord("C"))
        wait(lambda: color_copied(before, text), "new FlyPin-owned HEX clipboard text")
        wait(lambda: stage(None) and u.GetForegroundWindow() == origin, "C dismissed picker and restored source")
        settle(.2)
        require(matches(active) and u.GetDpiForWindow(ptr(origin)) == source_dpi, "Mode or source DPI changed")
        note(f"F01-14 verified {key} pointer={actual} lens={(lx, ly)} source=lens=clipboard={text}")
    note(f"F01-14 four directions verified at {sw}x{sh} DPI={source_dpi} actual125={source_dpi == 120}")


def run_worker():
    dev = current()
    require(dev.high and dev.key in listed() and matches(dev), "Unexpected worker display mode")
    win.scenario = scenario
    watchdog = threading.Timer(110, win.abort, args=("F01-14",))
    watchdog.daemon = True
    watchdog.start()
    try:
        # Reuse the ordinary document fixture and isolated resident process.
        win.run_one("tray-fresh", worker / "session", *dev.pixels)
    finally:
        watchdog.cancel()


def main():
    require(c.sizeof(Mode) == 220 and Mode.width.offset == 172, "Unexpected DEVMODEW layout")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    require(u.AreDpiAwarenessContextsEqual(ptr(u.GetThreadDpiAwarenessContext()), ptr(-4)),
            "Per-monitor v2 awareness required")
    win.desktop()
    require(u.GetSystemMetrics(80) == 1, "Single hosted display required")
    if measure:
        run_worker()
    else:
        controller()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        detail = str(error) if type(error) is RuntimeError else type(error).__name__
        note(f"FAIL F01-14 worker={measure} {detail}")
        sys.exit(1)
