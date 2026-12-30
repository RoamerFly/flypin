"""F09-14. Run on an isolated Windows Actions input desktop with WindowsRecordCue.targets."""
import ctypes as c
from ctypes import wintypes as w
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import threading

sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_classic_input as win  # rejects all but hosted Windows Actions
from windows_classic_input import (u, g, k, ptr, wait, require, note, desktop, settle, stage,
                                   pid, events, focus, press)
from windows_record_origin import row, position, click, W, H, original
from PIL import Image

left, right = (80, 52), (222, 54)
background = (46, 90, 152)
markers = [(24+30*i,)*3 for i in range(7)]


def verify(ffmpeg, movie, enabled):
    # The top-left tile is painted by the receiving process on its actual
    # mouse and keyboard events. Decode the video without reading app state.
    result = sp.run([str(ffmpeg), "-nostdin", "-hide_banner", "-protocol_whitelist", "file", "-i", str(movie),
                     "-map", "0:v:0", "-an", "-frames:v", "180", "-fps_mode", "passthrough",
                     "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"], cwd=movie.parent, stdin=sp.DEVNULL,
                    capture_output=True, timeout=22)
    info = result.stderr.decode("utf-8", "replace").split("Output #")[0]
    require(result.returncode == 0 and re.search(r"Video: h264[^\n]*\b320x128\b", info) and "Audio:" not in info,
            "Expected a silent H264 movie at original size")
    stride = W*H*3
    n, rest = divmod(len(result.stdout), stride)
    require(24 <= n < 180 and rest == 0, f"Unexpected frame count {n}")
    phases = []
    evidence = [0,0,0]
    row_count = [0]*7
    for i in range(n):
        image = Image.frombytes("RGB", (W,H), result.stdout[stride*i:stride*(i+1)])
        level = image.getpixel((16,16))
        phase = round((sum(level)/3-24)/30)
        require(0 <= phase <= 6 and max(abs(channel-markers[phase][0]) for channel in level) <= 10,
                f"Unidentified source marker {level} frame {i}")
        if not phases or phase != phases[-1]:
            phases.append(phase)
        row_count[phase] += 1
        for j,(px,py) in enumerate((left,right)):
            tile = image.crop((px-18,py-18,px+18,py+18))
            def color(p):
                r,green,b = p
                return green > 166 and green > r+34 and b > 118 if j == 0 else r > 154 and green > 140 and b < 106
            lit = [(x-18)**2+(y-18)**2 for y in range(36) for x in range(36) if color(tile.getpixel((x,y)))]
            if len(lit) >= 50:
                require(enabled and phase == j+1 and min(lit)>=11**2 and max(lit)<=18**2,
                        f"Unexpected ring at frame {i} phase {phase} slot {j}")
                evidence[j] += 1
        # Glyph, cap and original background have independent tests. A
        # blank dark bar or a text input shown without Ctrl must fail.
        strip = list(image.crop((95,H-42,225,H)).getdata())
        dark = sum(max(p) < 82 for p in strip)
        bright = sum(min(p) > 155 for p in strip)
        if dark >= 150 or bright >= 10:
            require(enabled and phase == 4 and dark > 550 and bright >= 12,
                    f"Unexpected keycap at {i} phase {phase}, dark={dark}, bright={bright}")
            evidence[2] += 1
        if not enabled or phase in (0,3,6):
            # Exclude the receiver's marker, but check both cue bands and
            # every other pixel for visible overlays in forbidden phases.
            changed = sum(max(abs(channel-base) for channel,base in zip(p, background)) > 33
                          for p in image.crop((40,0,W,H)).getdata())
            require(changed < 8, f"Unexpected overlay in phase {phase}, {changed} pixels at frame {i}")
    note(f"F09-14 frames={n} receiver={phases} counts={row_count} mint/gold/Ctrl+C={evidence}")
    require(phases == ([0,1,2,3,4,6] if enabled else [0,1,2,3,4]), "Unexpected input order or paused frames")
    require(min(row_count[p] for p in phases) >= 3 and (min(evidence)>=2 if enabled else not any(evidence)),
            "Insufficient independent evidence")


def run(mode):
    enabled = mode == "on"
    run_dir = win.base / ("flypin-cues-"+mode)
    run_dir.mkdir()
    app = shutil.copytree(win.publish, run_dir / "app")
    output = run_dir / "output"
    output.mkdir()
    movie = output / "演示 提示.mp4"
    brushes = [g.CreateSolidBrush(r | green << 8 | b << 16) for r,green,b in [*markers,background]]
    require(all(brushes), "Fixture brush unavailable")
    source = back = process = win.process = None
    phase = 0
    received = []
    paused = False
    painted = set()

    @win.callback
    def draw(hwnd, msg, wp, lp):
        nonlocal phase
        if msg == 15:
            ps = c.create_string_buffer(160)
            dc = u.BeginPaint(ptr(hwnd), ps)
            try:
                ok = u.FillRect(ptr(dc), c.byref(w.RECT(0,0,1024,768)), ptr(brushes[-1]))
                if hwnd == source:
                    ok = ok and u.FillRect(ptr(dc), c.byref(w.RECT(4,4,32,32)), ptr(brushes[phase]))
                if ok:
                    painted.add(hwnd)
            finally:
                u.EndPaint(ptr(hwnd), ps)
            return 0
        if hwnd == source:
            code = {0x201:1, 0x204:2}.get(msg)
            if msg == 0x100 and wp == ord("A") and not (u.GetKeyState(17) & 0x8000):
                code = 3
            if msg == 0x100 and wp == ord("C") and u.GetKeyState(17) & 0x8000:
                code = 4
            if code and received:
                received.append(code)
                phase = 5 if paused else code
                u.InvalidateRect(ptr(hwnd),None,False)
                u.UpdateWindow(ptr(hwnd))
                return 0
            if msg in (0x205,0x7b):
                return 0
        return u.DefWindowProcW(ptr(hwnd), msg, w.WPARAM(wp), w.LPARAM(lp))

    cls = win.WindowClass(0, draw, 0, 0, k.GetModuleHandleW(None), None, u.LoadCursorW(None,32512),
                          None, None, "FlyPinCue-"+mode)
    require(u.RegisterClassW(c.byref(cls)), "Cannot register cue page")

    def tap(hwnd, point, secondary=False):
        def guard():
            desktop()
            require(pid(hwnd) in (os.getpid(),process.pid) and u.WindowFromPoint(w.POINT(*point))==hwnd
                    and pid(u.GetForegroundWindow()) in (os.getpid(),process.pid), "Input outside cue fixture")
        guard()
        require(u.SetCursorPos(*point), "Cannot position mouse")
        settle(.09)
        guard()
        u.mouse_event(8 if secondary else 2,0,0,0,0)
        try:
            settle(.13)
        finally:
            u.mouse_event(16 if secondary else 4,0,0,0,0)

    def source_tap(secondary=False):
        a,b = right if secondary else left
        tap(source,(original[0]+a,original[1]+b),secondary)
        focus(source)

    def control(active):
        return wait(lambda: row("bar") if f"active={active}" in row("bar") and
                    f"paused={not active}" in row("bar") and "-" not in row("bar") else None,
                    "recording" if active else "pause", 20)

    def cue(expected):
        if enabled and not paused:
            wait(lambda: row("cue") == expected+["passive=True"], "passive cue "+str(expected), 2)
        else:
            settle(.28)
            require(row("cue")==["empty"], "Prompt visible when disabled")

    try:
        back = u.CreateWindowExW(0x08000088, cls.name, "Cue background", 0x80000000, 0,0,1024,768,
                                 None,None,cls.instance,None)
        source = u.CreateWindowExW(0x40008, cls.name, "Cue page", 0x80000000, *original,W,H,
                                   None,None,cls.instance,None)
        require(back and source, "Missing cue fixtures")
        for handle,show in ((back,4),(source,5)):
            u.ShowWindow(ptr(handle), show)
            u.UpdateWindow(ptr(handle))
        wait(lambda: {source,back} <= painted, "controlled source paint")
        env = {key: os.environ[key] for key in ("SystemRoot","WINDIR","SystemDrive","COMSPEC","RUNNER_TEMP",
               "GITHUB_ACTIONS","GITHUB_RUN_ID","RUNNER_ENVIRONMENT","RUNNER_OS") if key in os.environ}
        env.update(TEMP=str(run_dir), TMP=str(run_dir), USERPROFILE=str(run_dir), APPDATA=str(run_dir),
                   LOCALAPPDATA=str(run_dir), PATH=str(Path(env["SystemRoot"])/"System32"),
                   DOTNET_EnableDiagnostics="0", FLYPIN_INPUT_OBSERVE="1", FLYPIN_RECORD_CUES=mode)
        process = win.process = sp.Popen([str(app / win.exe.name)], cwd=app, env=env, stdin=sp.DEVNULL,
                                        stdout=sp.DEVNULL, stderr=sp.DEVNULL)
        process.folder = app
        wait(lambda: row("resident")==["ready"] and stage(None), "tray app", 15)
        settle(.5)
        require(all(u.WindowFromPoint(w.POINT(x,y))==back for x in (0,1023) for y in (0,767)), "Backdrop covered")
        require(u.WindowFromPoint(w.POINT(114,80))==source and u.SetCursorPos(114,80), "Page obscured")
        if u.GetForegroundWindow()!=source:
            desktop()
            u.mouse_event(2,0,0,0,0)
            u.mouse_event(4,0,0,0,0)
        wait(lambda: u.GetForegroundWindow()==source, "cue page active")
        press(source,0x70)
        picker=wait(lambda: stage(win.picker_title), "picker", 12)
        wait(lambda: any(s.startswith("ready ") for s in events()), "picker active")
        for x in (105,114):
            focus(picker)
            require(u.WindowFromPoint(w.POINT(x,80))==picker and u.SetCursorPos(x,80), "Page snap")
            settle(.14)
        wait(lambda: "hover=34,24,320,128" in row("picker"), "exact page")
        click(picker,(114,80))
        wait(lambda: "snapped=True" in row("picker") and "toolbar 34,24,320,128" in events(), "page selected")
        for hwnd in (back,source):
            require(u.SetWindowPos(ptr(hwnd),ptr(-2),0,0,0,0,0x13), "Cannot lower owned fixture")
        press(picker,ord("G"))
        dialog=wait(lambda: next((h for h,name in win.visible() if name=="录制选项" and
                                 u.GetForegroundWindow()==h),None), "recording options", 16)
        choices=wait(lambda: row("options") if "ready=True" in row("options") and
                     "cues=False" in row("options") and "-" not in row("options") else None, "silent normal mode")
        if enabled:
            click(dialog,position(choices[0]))
            wait(lambda: "cues=True" in row("options"), "cues enabled")
        click(dialog,position(choices[1]))
        control(True)
        strip=wait(lambda: next((h for h,name in win.visible() if name=="FlyPin · 录屏"),None), "live controller")
        settle(.7)
        received.append(0)
        start=len(events())
        source_tap()
        cue(["mint","-"])
        settle(.78)
        require(row("cue")==["empty"], "Primary cue did not expire")
        source_tap(True)
        cue(["gold","-"])
        settle(.78)
        require(row("cue")==["empty"], "Secondary cue did not expire")
        press(source,ord("A"))
        settle(.6)
        require(row("cue")==["empty"], "Ordinary letter was displayed")
        press(source,ord("C"),ctrl=True)
        cue(["-","Ctrl+C"])
        settle(.44)
        require(received==[0,1,2,3,4], f"Unexpected page events {received}")
        note(f"F09-14 {mode} actual source left/right, plain A, Ctrl+C, controller still active")
        if enabled:
            tap(strip,position(control(True)[0]))
            control(False)
            paused=True
            start=len(events())
            source_tap()
            press(source,ord("C"),ctrl=True)
            cue([])
            require(received==[0,1,2,3,4,1,4] and phase==5, "Page did not receive input during pause")
            phase=6
            u.InvalidateRect(ptr(source),None,False)
            u.UpdateWindow(ptr(source))
            settle(.2)
            tap(strip,position(control(False)[0]))
            control(True)
            settle(.8)
            note("F09-14 paused clicks and Ctrl+C delivered to page, resume on clean tile")
        require(not any(s.startswith("real cue ") and s!="real cue empty" for s in events()[start:]),
                "Cues unexpectedly activated when disabled, paused or resumed")
        tap(strip,position(control(True)[1]))
        wait(lambda: row("editing")==["opened"], "stop and edit", 16)
        wait(lambda: row("complete")==["saved"] and row("export")==["True"], "isolated MP4 export", 28)
        require(list(output.iterdir())==[movie], "Unexpected editor output")
        verify(app/"env/bin/ffmpeg.exe",movie,enabled)
        note(f"PASS F09-14 {mode} controller, source and exported movie agree")
    finally:
        if process:
            if process.poll() is None:
                process.terminate()
            process.wait(timeout=5)
        for hwnd in (source,back):
            if hwnd:
                u.DestroyWindow(ptr(hwnd))
        u.UnregisterClassW(cls.name,ptr(cls.instance))
        for brush in brushes:
            g.DeleteObject(ptr(brush))


def main():
    modes=sys.argv[1:]
    require(modes and set(modes)<={"off","on"} and len(modes)==len(set(modes)), "Choose off and/or on")
    require(win.exe.resolve(strict=True)==win.exe and not (win.publish/"env/data").exists() and
            (win.publish/"env/recorder/FlyPin.Recording.exe").is_file(), "Fresh isolated Windows publish required")
    with (win.publish/"env/bin/ffmpeg.exe").open("rb") as f:
        require(hashlib.file_digest(f,"sha256").hexdigest()=="09948d4cdd0650da6ff5a87577469f2a218dc2615ae379f8f734d24c49de0f73",
                "Unexpected FFmpeg binary")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    desktop()
    require(tuple(u.GetSystemMetrics(i) for i in (0,1,80))==(1024,768,1), "Expected hosted single 1024x768 desktop")
    failed=[]
    for mode in modes:
        watchdog=threading.Timer(110,win.abort,args=(mode,))
        watchdog.daemon=True
        watchdog.start()
        try:
            run(mode)
        except Exception as exc:
            detail=[s for s in events() if s.startswith("real ")][-7:] if win.process else []
            note(f"FAIL F09-14 {mode} {exc} {detail}")
            failed.append(mode)
        finally:
            watchdog.cancel()
    require(not failed, "F09-14 failed "+",".join(failed))


if __name__=="__main__":
    try:
        main()
        note("PASS")
    except Exception as exc:
        note("FAIL "+str(exc))
        raise
