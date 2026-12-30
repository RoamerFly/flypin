"""F09-04, guarded live Windows desktop. Upload only flypin-input-proof/checks.txt."""
import ctypes as c
from ctypes import wintypes as w
from hashlib import sha256
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import threading

sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_classic_input as win  # rejects all but disposable Windows Actions VMs
from windows_classic_input import (u, g, k, ptr, wait, require, note, desktop, settle, stage,
                                   pid, events, focus, press)

W, H = 320, 128
original, shifted = (34, 24), (652, 24)
blue = (34, 102, 187)
markers = [(237, 68, 53), (39, 198, 104), (39, 102, 222), (245, 198, 40)]
cover_color = (218, 51, 196)
title = "录制选项"


def row(tag, since=0):
    match = [line for line in events()[since:] if line.startswith("real "+tag+" ")]
    return match[-1].split()[2:] if match else []


def position(s):
    return tuple(map(int, s.split(",")))


def click(hwnd, pt, *, popup=False):
    def check():
        desktop()
        target = u.WindowFromPoint(w.POINT(*pt))
        require(pid(hwnd) == win.process.pid and pid(target) == win.process.pid
                and (target == hwnd or popup) and pid(u.GetForegroundWindow()) == win.process.pid,
                f"Internal control lost or covered at {pt}")
    check()
    require(u.SetCursorPos(*pt), "Mouse position failed")
    settle(.11)
    check()
    u.mouse_event(2, 0, 0, 0, 0)
    u.mouse_event(4, 0, 0, 0, 0)
    settle(.15)


def select(origin, back, target, fresh):
    # The background and document are both above other applications during
    # F1. Lower only these fixture windows before opening the workbench.
    desktop()
    px, py = target
    left = (px+82, py+56)
    require(u.WindowFromPoint(w.POINT(*left)) == origin and u.SetCursorPos(*left), "Source obscured")
    if u.GetForegroundWindow() != origin:
        u.mouse_event(2, 0, 0, 0, 0)
        u.mouse_event(4, 0, 0, 0, 0)
    wait(lambda: u.GetForegroundWindow() == origin, "source active")
    settle(.3)
    require(all(pid(u.WindowFromPoint(w.POINT(a, b))) in (os.getpid(), win.process.pid)
                for a in (0, 1023) for b in (0, 767)), "Fixture backdrop unavailable")
    first = len(events())
    press(origin, 0x70)
    host = wait(lambda: stage(win.picker_title), "F1 selection", 12)
    wait(lambda: any(line.startswith("ready ") for line in events()[first:]), "picker active")
    for dx in (-22, 0):
        focus(host)
        point = (left[0]+dx, left[1])
        require(u.WindowFromPoint(w.POINT(*point)) == host and u.SetCursorPos(*point), "Picker not hit")
        settle(.14)
    box = f"{px},{py},{W},{H}"
    wait(lambda: "hover="+box in row("picker", first), "native window hover "+box)
    click(host, left)
    wait(lambda: "toolbar "+box in events()[first:] and "snapped=True" in row("picker", first),
         "actual client snap "+box)
    for hwnd in (back, origin):
        require(u.SetWindowPos(ptr(hwnd), ptr(-2), 0, 0, 0, 0, 0x13), "Cannot lower fixture")
    if fresh:
        press(host, ord("G"))
        note(f"F09-04 current F1 selection {box} confirmed with G")
    else:
        command = wait(lambda: row("picker", first)[0] if row("picker", first)[0] != "-" else None,
                       "send to workbench")
        click(host, position(command))


def verify_movie(ffmpeg, movie):
    require(movie.is_file() and movie.stat().st_size > 0, "Missing output")
    result = sp.run([str(ffmpeg), "-nostdin", "-hide_banner", "-protocol_whitelist", "file",
                     "-i", str(movie), "-map", "0:v:0", "-an", "-frames:v", "80", "-fps_mode", "passthrough",
                     "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"], cwd=movie.parent,
                    stdin=sp.DEVNULL, capture_output=True, timeout=18)
    info = result.stderr.decode("utf-8", "replace").split("Output #")[0]
    require(result.returncode == 0 and re.search(r"Video: h264[^\n]*\b320x128\b", info)
            and "Audio:" not in info, "Expected an independently decodable silent 320x128 H264 video")
    block = W*H*3
    n, remainder = divmod(len(result.stdout), block)
    require(not remainder and 6 <= n < 80, f"Unexpected decoded frame count {n}")
    # Unequal quadrants distinguish not only the window but the actual
    # cropped region. Probe every decoded frame, including frame zero.
    worst = 0
    for index in range(n):
        for x in (6, 93, 104, 216, 312):
            for y in (6, 41, 54, 92, 120):
                expected = markers[(x >= 100) + 2*(y >= 48)]
                at = index*block + (y*W+x)*3
                rgb = tuple(result.stdout[at:at+3])
                diff = max(abs(a-b) for a,b in zip(rgb, expected))
                require(diff <= 22, f"Frame {index} at {x},{y} got {rgb} expected {expected}")
                worst = max(worst, diff)
    note(f"Independent decode H264 silent {W}x{H}, first and all {n} frames x 25 samples, max RGB error {worst}")


def run(route):
    desktop()
    scratch = win.base / ("flypin-origin-"+route)
    scratch.mkdir()
    output = scratch / "output"
    output.mkdir()
    movie = output / "录制 样图.mp4"
    app = shutil.copytree(win.publish, scratch / "app")
    data = app / "env" / "data"
    data.mkdir()
    colors = [blue, *markers, cover_color, (46, 42, 51)]
    brushes = [g.CreateSolidBrush(r | green << 8 | b << 16) for r, green, b in colors]
    require(all(brushes), "Cannot allocate GDI brushes")
    kinds = {}
    painted = {}
    handles = set()
    process = None
    win.process = None

    @win.callback
    def paint(hwnd, msg, wp, lp):
        if msg == 15:
            ps = c.create_string_buffer(160)
            dc = u.BeginPaint(ptr(hwnd), ps)
            try:
                code = kinds.get(hwnd, 6)
                def fill(i, a, b, right, bottom):
                    return u.FillRect(ptr(dc), c.byref(w.RECT(a, b, right, bottom)), ptr(brushes[i]))
                if code == 1:
                    ok = (fill(1,0,0,100,48) and fill(2,100,0,W,48) and
                          fill(3,0,48,100,H) and fill(4,100,48,W,H))
                else:
                    ok = fill(code,0,0,1024,768)
                if ok:
                    painted[hwnd] = code
            finally:
                u.EndPaint(ptr(hwnd), ps)
            return 0
        return u.DefWindowProcW(ptr(hwnd), msg, w.WPARAM(wp), w.LPARAM(lp))

    cls = win.WindowClass(0, paint, 0, 0, k.GetModuleHandleW(None), None,
                          u.LoadCursorW(None, 32512), None, None, "FlyPinRecording-"+route)
    require(u.RegisterClassW(c.byref(cls)), "Cannot register source")

    def window(code, xy, size, active):
        handle = u.CreateWindowExW(0x40008 if active else 0x08000088, cls.name, f"Controlled source {code}",
                                   0x80000000, *xy, *size, None, None, cls.instance, None)
        require(handle and pid(handle) == os.getpid(), "Not a fixture HWND")
        handles.add(handle)
        kinds[handle] = code
        u.ShowWindow(ptr(handle), 5 if active else 4)
        u.UpdateWindow(ptr(handle))
        wait(lambda: painted.get(handle) == code, "source painted")
        return handle

    def validate(handle, point, rgb):
        desktop()
        require(u.WindowFromPoint(w.POINT(*point)) == handle and handle in handles, "Target area covered")
        u.GetDC.restype = ptr
        dc = u.GetDC(None)
        require(dc, "No desktop pixel access")
        try:
            value = g.GetPixel(ptr(dc), *point)
            actual = tuple((value >> (8*i)) & 255 for i in range(3))
            require(actual == rgb, f"Wrong fixture marker at {point}: {actual}")
        finally:
            u.ReleaseDC(None, ptr(dc))

    def check_original():
        row_data = row("board")
        require("bound=True" in row_data and "box=34,24,320,128" in row_data
                and "color=34,102,187" in row_data, "Workbench lost original identity or blue pixels")
        return row_data[0]

    try:
        back = window(6, (0,0), (1024,768), False)
        source = window(0, original, (W,H), True)
        env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC", "RUNNER_TEMP",
               "GITHUB_ACTIONS", "GITHUB_RUN_ID", "RUNNER_ENVIRONMENT", "RUNNER_OS") if key in os.environ}
        env.update(TEMP=str(scratch), TMP=str(scratch), USERPROFILE=str(scratch), APPDATA=str(scratch),
                   LOCALAPPDATA=str(scratch), PATH=str(Path(env["SystemRoot"])/"System32"),
                   DOTNET_EnableDiagnostics="0", FLYPIN_INPUT_OBSERVE="1", FLYPIN_RECORD_WIN=route,
                   FLYPIN_DOCUMENT=str(source), FLYPIN_CLIENT=str(os.getpid()))
        process = win.process = sp.Popen([str(app / win.exe.name)], cwd=app, env=env, stdin=sp.DEVNULL,
                                        stdout=sp.DEVNULL, stderr=sp.DEVNULL)
        process.folder = app
        wait(lambda: row("resident") == ["ready"] and stage(None), "one isolated tray process", 16)
        settle(.45)
        validate(source, (120,80), blue)
        select(source, back, original, False)
        wait(lambda: row("board") and row("board")[0] != "-", "original workbench")
        media = check_original()
        note(f"{route} F1 original snap 34,24 320x128 blue, workbench bound to same source HWND and PID")
        board = wait(lambda: stage("FlyPin · 截图与复拍"), "workbench foreground")
        if route == "fresh":
            # The first selection lowered the two fixture windows for the
            # workbench menu. Cover the taskbar again before the second F1.
            for hwnd in (back, source):
                require(u.SetWindowPos(ptr(hwnd), ptr(-1), 0, 0, 0, 0, 0x13), "Cannot restore owned backdrop")
            new = window(0, shifted, (W,H), True)
            # One new F1 selection must take precedence over the old document.
            select(new, back, shifted, True)
        else:
            click(board, position(media))
            item = wait(lambda: row("menu") if row("menu") and row("menu")[0] != "-" else None,
                        "workbench recording menu")
            click(board, position(item[0]), popup=True)
        # ShowResultDialog maps an invisible, untitled owner while the board
        # is hidden. Insist on the real owned options HWND in the foreground.
        dialog = wait(lambda: next((h for h, name in win.visible() if name == title and
                                     u.GetForegroundWindow() == h), None), "recording options", 16)
        choices = wait(lambda: row("options") if "quick=False" in row("options") and
                       "-" not in row("options") else None, "available start controls")
        require("silent=True" in choices and not any(output.iterdir()), "Silent recording with no devices required")
        click(dialog, position(choices[0]))
        wait(lambda: "quick=True" in row("options"), "quick recording selected")
        if route in ("closed", "fresh"):
            require(u.DestroyWindow(ptr(source)) and not u.IsWindow(ptr(source)), "Source was not destroyed")
            handles.remove(source)
        if route == "covered":
            cover = window(5, (110,66), (92,56), False)
            settle(.35)
            validate(cover, (150,88), cover_color)
            validate(source, (60,48), blue)
        elif route == "closed":
            settle(.3)
            validate(back, (120,80), colors[6])
        else:
            live = new if route == "fresh" else source
            kinds[live] = 1
            require(u.SetWindowPos(ptr(live), ptr(-1), *shifted, W, H, 0x10), "Move rejected")
            u.InvalidateRect(ptr(live), None, False)
            u.UpdateWindow(ptr(live))
            wait(lambda: painted.get(live) == 1, "live repaint")
            settle(.45)
            for i, (dx, dy) in enumerate(((20,20),(270,20),(20,90),(270,90))):
                validate(live, (shifted[0]+dx, shifted[1]+dy), markers[i])
            validate(back, (120,80), colors[6])
        note(f"{route} options open, live source change verified, silent quick MP4, output empty")
        focus(dialog)
        since = len(events())
        click(dialog, position(row("options")[1]))
        wait(lambda: row("confirmed", since) == ["True"], "confirmed isolated file path")
        if route in ("closed", "covered"):
            wait(lambda: "blocked=True" in row("return", since) or row("bar", since), "source refusal")
            settle(.4)
            require(not row("bar", since) and row("return", since) == ["blocked=True", "saved=False", "sessions=0"]
                    and not any(output.iterdir()), "Invalid source started a session or produced output")
            require(stage("FlyPin · 截图与复拍"), "Workbench not restored after refusal")
            check_original()
            note(f"PASS F09-04 {route} visible source refused: {' '.join(row('status'))}, no toolbar/session/file")
        else:
            wait(lambda: "active=True" in row("bar", since) and "-" not in row("bar", since),
                 "live recording started", 20)
            strip = wait(lambda: stage("FlyPin · 快速 MP4"), "recording controller")
            settle(1.4)
            require(any(output.glob(".FlyPin-*")) and not movie.exists(), "Expected a live recording session")
            click(strip, position(row("bar")[0]))
            wait(lambda: movie.is_file() and "saved=True" in row("return", since), "saved quiet MP4", 25)
            require(row("return", since) == ["blocked=False", "saved=True", "sessions=1"]
                    and list(output.iterdir()) == [movie], "One session must yield exactly one file")
            check_original()
            verify_movie(app / "env/bin/ffmpeg.exe", movie)
            note(f"PASS F09-04 {route} first frame matches live 652,24 with original workbench still blue")
    finally:
        if process is not None:
            if process.poll() is None:
                process.terminate()
            process.wait(timeout=5)
        for hwnd in handles:
            u.DestroyWindow(ptr(hwnd))
        u.UnregisterClassW(cls.name, ptr(cls.instance))
        for brush in brushes:
            g.DeleteObject(ptr(brush))


def main():
    routes = sys.argv[1:]
    require(routes and set(routes) <= {"move", "closed", "covered", "fresh"} and len(set(routes)) == len(routes),
            "Expected distinct F09-04 scenarios")
    require(win.exe.resolve(strict=True) == win.exe and not (win.publish/"env/data").exists() and
            all((win.publish/name).is_file() for name in ("FlyPin.Save.dll", "coreclr.dll",
                "env/recorder/coreclr.dll", "env/recorder/FlyPin.Recording.exe")), "Expected fresh Windows publish")
    encoder = win.publish / "env/bin/ffmpeg.exe"
    with encoder.open("rb") as f:
        digest = sha256()
        for block in iter(lambda: f.read(1048576), b""):
            digest.update(block)
    require(digest.hexdigest() == "09948d4cdd0650da6ff5a87577469f2a218dc2615ae379f8f734d24c49de0f73",
            "Expected the project's pinned FFmpeg")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    desktop()
    require(tuple(u.GetSystemMetrics(i) for i in (0,1,80)) == (1024,768,1), "Expected hosted single 1024x768 desktop")
    failed = []
    for route in routes:
        watchdog = threading.Timer(90, win.abort, args=(route,))
        watchdog.daemon = True
        watchdog.start()
        try:
            run(route)
        except Exception as exc:
            detail = [s for s in events() if s.startswith("real ")][-6:] if win.process else []
            note(f"FAIL F09-04 {route} {exc}, {detail}")
            failed.append(route)
        finally:
            watchdog.cancel()
    require(not failed, "F09-04 failed "+",".join(failed))


if __name__ == "__main__":
    try:
        main()
        note("PASS")
    except Exception as exc:
        note("FAIL "+str(exc))
        raise
