"""F06-11. Actual input and FlyPin-owned clipboard pixels on a disposable Windows VM."""
import ctypes as c
from ctypes import wintypes as w
import io
import json
import os
from pathlib import Path
import random
import shutil
import struct
import subprocess
import sys
import threading

sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_classic_input as win  # enforces Windows github-hosted before creating the proof folder
from windows_classic_input import (u, g, k, ptr, x, y, width, height, desktop, events, focus, pid, note,
                                   require, press, settle, stage, wait)
from PIL import Image, BmpImagePlugin, ImageChops


class Cursor(c.Structure):
    _fields_ = [("size", w.DWORD), ("flags", w.DWORD), ("handle", ptr), ("point", w.POINT)]


class Icon(c.Structure):
    _fields_ = [("icon", w.BOOL), ("x", w.DWORD), ("y", w.DWORD), ("mask", ptr), ("color", ptr)]


def header(h):
    return struct.pack("<IiiHHIIiiII", 40, width, -h, 1, 32, 0, 0, 0, 0, 0, 0)


def cursor_at(point, cross):
    cursor = Cursor(c.sizeof(Cursor))
    return (u.GetCursorInfo(c.byref(cursor)) and cursor.flags & 1 and cursor.handle == cross
            and (cursor.point.x, cursor.point.y) == point)


def draw_cross(image, cross, hotspot):
    # DrawIconEx against the known full document, independent of the FlyPin
    # stitcher, viewport clipping, owned cursor copy and retained position.
    for function in (g.CreateCompatibleDC, g.CreateDIBSection, g.SelectObject):
        function.restype = ptr
    info = Icon()
    require(u.GetIconInfo(ptr(cross), c.byref(info)), "No system cursor hotspot")
    dc = surface = old = None
    try:
        dc = g.CreateCompatibleDC(None)
        require(dc, "Memory DC unavailable")
        storage = ptr()
        surface = g.CreateDIBSection(ptr(dc), header(image.height), 0, c.byref(storage), None, 0)
        require(surface and storage.value, "Missing reference DIB")
        old = g.SelectObject(ptr(dc), ptr(surface))
        require(old and old != ptr(-1).value, "Reference bitmap unavailable")
        raw = image.convert("RGBA").tobytes("raw", "BGRA")
        c.memmove(storage, raw, len(raw))
        require(u.DrawIconEx(ptr(dc), hotspot[0]-info.x, hotspot[1]-info.y, ptr(cross), 0, 0, 0, None, 3)
                and g.GdiFlush(), "Cannot render independent cursor")
        result = Image.frombytes("RGB", image.size, c.string_at(storage, len(raw)), "raw", "BGRX")
        count = sum(a != b for a, b in zip(image.getdata(), result.getdata()))
        require(count >= 16, "Windows cross has no distinctive pixels")
        note(f"Reference cross hotspot={hotspot} changedPixels={count}")
        return result
    finally:
        if old:
            g.SelectObject(ptr(dc), ptr(old))
        for item in (surface, info.color, info.mask):
            if item:
                g.DeleteObject(ptr(item))
        if dc:
            g.DeleteDC(ptr(dc))


def copied(before, size):
    def owned():
        if (u.GetClipboardSequenceNumber() == before or pid(u.GetClipboardOwner()) != win.process.pid
                or not u.OpenClipboard(None)):
            return None
        try:
            require(pid(u.GetClipboardOwner()) == win.process.pid, "Clipboard ownership changed")
            for fmt in (u.RegisterClipboardFormatW("PNG"), 17, 8):
                if not fmt or not u.IsClipboardFormatAvailable(fmt):
                    continue
                handle = u.GetClipboardData(fmt)
                if not handle:
                    continue
                length = k.GlobalSize(ptr(handle))
                require(0 < length < width * (height + 120) * 8 + 65536, "Unexpected clipboard size")
                data = k.GlobalLock(ptr(handle))
                require(data, "Cannot map FlyPin bitmap")
                try:
                    return fmt, c.string_at(data, length)
                finally:
                    k.GlobalUnlock(ptr(handle))
        finally:
            u.CloseClipboard()

    fmt, payload = wait(owned, "new FlyPin-owned long image")
    with io.BytesIO(payload) as stream:
        image = BmpImagePlugin.DibImageFile(stream) if fmt in (8, 17) else Image.open(stream, formats=["PNG"])
        require(image.size == size, f"Wrong stitched size {image.size} expected {size}")
        return image.convert("RGB")


def drag(origin, back, sw, sh):
    focus(origin)
    require(stage(None), "Unexpected window before selection")
    press(origin, 0x70)
    picker = wait(lambda: stage(win.picker_title), "foreground picker", 14)
    wait(lambda: any(line.startswith("ready ") for line in events()), "picker layout")

    def move(i):
        focus(picker)
        a, b = x + width*i//12, y + height*i//12
        require(u.WindowFromPoint(w.POINT(a, b)) == picker, "Foreign window over picker")
        u.mouse_event(0x8001, ((a*2+1)*32768)//sw, ((b*2+1)*32768)//sh, 0, 0)
        settle(.065)
        p = w.POINT()
        require(u.GetCursorPos(c.byref(p)) and (p.x, p.y) == (a, b), "Drag missed pixel")

    win.approach_picker(picker, move)
    focus(picker)
    require(u.WindowFromPoint(w.POINT(x, y)) == picker, "Drag anchor obscured")
    u.mouse_event(2, 0, 0, 0, 0)
    try:
        wait(lambda: any(s.startswith("pressed anchor=True ") for s in events()), "drag start")
        require(u.GetAsyncKeyState(1) & 0x8000, "Missing mouse down")
        for i in range(1, 13):
            move(i)
    finally:
        u.mouse_event(4, 0, 0, 0, 0)
    wait(lambda: f"toolbar {x},{y},{width},{height}" in events(), "exact F1 rectangle")
    for hwnd in (back, origin):
        require(u.SetWindowPos(ptr(hwnd), ptr(-2), 0, 0, 0, 0, 0x13), "Cannot lower owned fixture")
    press(picker, ord("L"))
    return wait(lambda: next((h for h, title in win.visible() if title == "FlyPin 滚动截图"), None),
                "L opened live scroll toolbar")


def layout(h):
    rows = [s.split() for s in events() if s.startswith("long ")]
    if rows and len(rows[-1]) == 5 and rows[-1][1] == f"{width}×{h}" and rows[-1][4] == "ready=True":
        return [tuple(map(int, part.split(","))) for part in rows[-1][2:4]]


def trial(origin, back, sw, sh, mode, cross, document, wheels, paints):
    before = u.GetClipboardSequenceNumber()
    bar = drag(origin, back, sw, sh)
    wait(lambda: layout(height), "initial live dimensions")
    settle(.6)
    note(f"{mode} F1 drag {width}x{height} at {x},{y}, L opened toolbar")

    def guard(target, point):
        desktop()
        require(pid(origin) == os.getpid() and pid(bar) == win.process.pid and
                u.GetForegroundWindow() in (origin, bar) and u.WindowFromPoint(w.POINT(*point)) == target,
                "Input target or foreground left the fixture")

    def move(target, point):
        guard(target, point)
        require(u.SetCursorPos(*point), "Cursor move failed")
        settle(.12)
        guard(target, point)
        p = w.POINT()
        require(u.GetCursorPos(c.byref(p)) and (p.x, p.y) == point, "Position mismatch")
        if target == origin:
            wait(lambda: cursor_at(point, cross), "actual visible system cross at "+str(point))

    def click(target, point):
        move(target, point)
        guard(target, point)
        u.mouse_event(2, 0, 0, 0, 0)
        u.mouse_event(4, 0, 0, 0, 0)

    # The document receives the wheel even outside the crop. Only a real
    # WM_MOUSEWHEEL changes its content. The strip reports FlyPin's length.
    first = (x+138, y+height-20)
    outside = (x-44, y+110)
    final = (x+285, y+97)
    if u.GetForegroundWindow() == bar:
        click(origin, first)
    wait(lambda: u.GetForegroundWindow() == origin, "source active for physical wheel")

    def wheel(point, delta, position):
        move(origin, point)
        focus(origin)
        guard(origin, point)
        n = len(wheels)
        require(cursor_at(point, cross), "Wheel cursor changed")
        u.mouse_event(0x800, 0, 0, delta, 0)
        wait(lambda: len(wheels) > n and paints[-1:] == [position], "source wheel and repaint")
        require(wheels[n:] == [(delta, position)], f"Unexpected wheel events {wheels}")
        wait(lambda: layout(height + position), "stitched height "+str(height+position))
        settle(.4)
        require(layout(height + position) and cursor_at(point, cross), "Stitch or pointer did not settle")
        note(f"{mode} wheel={delta} sourceY={position} cursor={point} stitched={width}x{height+position}")

    wheel(first, -120, 60)
    if mode == "inside":
        wheel((x+215, y+180), -120, 120)
        wheel(final, 120, 60)
    else:
        # At document row 280 the first hotspot is cut when returning to 0.
        # Forward growth must not resurrect that pointer or an earlier one.
        wheel(outside, 120, 0)
        wheel(outside, -120, 60)
    label, button = layout(height+60)
    clean = document.crop((0, 0, width, height+60))
    require(u.GetClipboardSequenceNumber() == before, "Premature clipboard write")
    if mode == "inside":
        # Give the strip keyboard focus through its non-command dimension
        # label, then leave the real pointer inside until Ctrl+C completes.
        click(bar, label)
        wait(lambda: u.GetForegroundWindow() == bar, "scroll toolbar activated by label click")
        move(origin, final)
        settle(.65)
        require(cursor_at(final, cross), "No visible endpoint cross at copy")
        expected = draw_cross(clean, cross, (final[0]-x, final[1]-y+60))
        press(bar, ord("C"), ctrl=True)
    else:
        require(cursor_at(outside, cross) and not (x <= button[0] < x+width and y <= button[1] < y+height),
                "Final pointer must stay outside")
        expected = clean
        click(bar, button)
    actual = copied(before, expected.size)
    wait(lambda: "long closed" in events(), "long toolbar closes after copy")
    diff = ImageChops.difference(actual, expected).getbbox()
    require(diff is None, f"Unexpected copied pixels bounding box={diff} differences="+
            str(sum(a != b for a, b in zip(actual.getdata(), expected.getdata()))))
    note(f"PASS F06-11 {mode} all {actual.width*actual.height} RGB pixels, " +
         ("one native cross after reverse" if mode == "inside" else "no ghost after trim and regrowth"))


def source(sw, sh, mode):
    # Two owned windows cover all pixels at F1. The origin is a normal
    # framed document at (32,32), with a deterministic scrollable image.
    cross = u.LoadCursorW(None, 32515)
    brush = g.CreateSolidBrush(0x4C3A25)
    require(cross and brush, "Native fixture resources")
    document = Image.frombytes("RGB", (width, height+120), random.Random(6011).randbytes(width*(height+120)*3))
    raw = document.convert("RGBA").tobytes("raw", "BGRA")
    position = 0
    wheels, paints, failures = [], [], []
    origin = back = None

    @win.callback
    def draw(hwnd, msg, wp, lp):
        nonlocal position
        if hwnd == origin and msg == 0x20a:
            delta = c.c_short(wp >> 16).value
            position = max(0, min(120, position - delta//2))
            wheels.append((delta, position))
            u.InvalidateRect(ptr(hwnd), None, False)
            u.UpdateWindow(ptr(hwnd))
            return 0
        if msg == 15:
            ps = c.create_string_buffer(160)
            dc = u.BeginPaint(ptr(hwnd), ps)
            try:
                rect = w.RECT(0, 0, sw, sh)
                if not dc or not u.FillRect(ptr(dc), c.byref(rect), ptr(brush)):
                    failures.append("background")
                if hwnd == origin:
                    start = position * width * 4
                    pixels = raw[start:start + width*height*4]
                    if g.SetDIBitsToDevice(ptr(dc), x-32, y-32, width, height, 0, 0, 0, height,
                                           pixels, header(height), 0) != height:
                        failures.append("document")
                    paints.append(position)
            finally:
                u.EndPaint(ptr(hwnd), ps)
            return 0
        return u.DefWindowProcW(ptr(hwnd), msg, w.WPARAM(wp), w.LPARAM(lp))

    cls = win.WindowClass(0, draw, 0, 0, k.GetModuleHandleW(None), None, cross, None, None, "FlyPinScroll-"+mode)
    require(u.RegisterClassW(c.byref(cls)), "Window class registration failed")
    try:
        back = u.CreateWindowExW(0x08000088, cls.name, "FlyPin cover", 0x80000000,
                                 0, 0, sw, sh, None, None, cls.instance, None)
        origin = u.CreateWindowExW(0x40008, cls.name, "FlyPin long image", 0x00CF0000,
                                   *win.document_rect(sw, sh), None, None, cls.instance, None)
        require(origin and back, "No disposable windows")
        for hwnd, show in ((back, 4), (origin, 5)):
            u.ShowWindow(ptr(hwnd), show)
            u.UpdateWindow(ptr(hwnd))
        u.SetForegroundWindow(ptr(origin))
        require(u.SetCursorPos(x, y) and u.WindowFromPoint(w.POINT(x, y)) == origin, "Document obscured")
        if u.GetForegroundWindow() != origin:
            desktop()
            u.mouse_event(2, 0, 0, 0, 0)
            u.mouse_event(4, 0, 0, 0, 0)
        wait(lambda: paints and u.GetForegroundWindow() == origin, "document foreground")
        client = w.POINT()
        require(u.ClientToScreen(ptr(origin), c.byref(client)) and (client.x, client.y) == (32, 32),
                "Unexpected client offset")
        require(u.SetCursorPos(x, y), "Cannot place pointer")
        settle(.35)
        for a, b in ((0, 0), (0, sh-1), (sw-1, 0), (sw-1, sh-1), (x, y), (x+width, y+height)):
            require(u.WindowFromPoint(w.POINT(a, b)) == (origin if x <= a <= x+width else back),
                    "Runner screen not fully covered by our fixture")
        require(not failures and paints[-1] == 0, "Initial painting failed")
        trial(origin, back, sw, sh, mode, cross, document, wheels, paints)
        require(not failures, "GDI painting failed")
    finally:
        for hwnd in (origin, back):
            if hwnd:
                u.DestroyWindow(ptr(hwnd))
        u.UnregisterClassW(cls.name, ptr(cls.instance))
        g.DeleteObject(ptr(brush))


def main():
    require(sys.argv[1:] in (["both"], ["inside"], ["outside"]), "Expected both, inside or outside")
    require(win.exe.resolve(strict=True) == win.exe and not (win.publish / "env").exists()
            and all((win.publish / f).is_file() for f in ("FlyPin.Save.dll", "coreclr.dll", "hostfxr.dll")),
            "Fresh self-contained Windows application required")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    desktop()
    sw, sh = u.GetSystemMetrics(0), u.GetSystemMetrics(1)
    require(u.GetSystemMetrics(80) == 1 and sw >= 800 and sh >= 600, "Expected a single test display")
    note(f"Hosted Windows F06-11 {sw}x{sh} default input desktop")
    failed = []
    for mode in (("inside", "outside") if sys.argv[1] == "both" else sys.argv[1:]):
        scratch = win.base / ("flypin-long-"+mode)
        scratch.mkdir()
        folder = shutil.copytree(win.publish, scratch / "app")
        data = folder / "env" / "data"
        data.mkdir(parents=True)
        (data / "long-capture.json").write_text(json.dumps(dict(LongHorizontal=False, LongTrimReverse=True,
            LongIncludeCursor=True, LongShortcuts=True)), encoding="utf-8")
        env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC") if key in os.environ}
        env.update(TEMP=str(scratch), TMP=str(scratch), USERPROFILE=str(scratch), LOCALAPPDATA=str(scratch),
                   APPDATA=str(scratch), PATH=str(Path(env["SystemRoot"])/"System32"), DOTNET_EnableDiagnostics="0",
                   FLYPIN_INPUT_OBSERVE="1", FLYPIN_WATCH_LONG="1")
        process = win.process = subprocess.Popen([str(folder / win.exe.name)], cwd=folder, env=env,
            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        process.folder = folder
        watchdog = threading.Timer(64, win.abort, args=(mode,))
        watchdog.daemon = True
        watchdog.start()
        try:
            u.WaitForInputIdle(ptr(int(process._handle)), 10000)
            settle(2)
            source(sw, sh, mode)
        except Exception as exc:
            note(f"FAIL {mode} {exc} state={events()[-4:]}")
            failed.append(mode)
        finally:
            watchdog.cancel()
            if process.poll() is None:
                process.terminate()
            process.wait(timeout=4)
    require(not failed, "F06-11 failed for " + ", ".join(failed))


if __name__ == "__main__":
    try:
        main()
        note("PASS")
    except Exception as exc:
        note("FAIL "+str(exc))
        raise
