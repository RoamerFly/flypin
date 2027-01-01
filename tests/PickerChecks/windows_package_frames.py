"""Capture only our fixture HWND and recover a two-part FFV1 recording with the packaged Windows workers."""
import array
import ctypes as c
import ctypes.wintypes as w
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess as sp
import sys
import threading
import time
import traceback
import uuid

from windows_edge_package import isolated, require, digest, zone


def private_window(title, ready, identity, phase, painted):
    # The source is a custom window on the non-input desktop. Use GDI to
    # draw the same content on WM_PAINT and on the worker's WM_PRINT.
    isolated()
    user = c.WinDLL("user32", use_last_error=True)
    gdi = c.WinDLL("gdi32")
    user.SetThreadDpiAwarenessContext(c.c_void_p(-4))
    proc = c.WINFUNCTYPE(c.c_ssize_t, w.HWND, w.UINT, w.WPARAM, w.LPARAM)

    class WindowClass(c.Structure):
        _fields_ = [("style", w.UINT), ("callback", proc), ("classExtra", c.c_int), ("extra", c.c_int),
                    ("instance", w.HANDLE), ("icon", w.HANDLE), ("cursor", w.HANDLE), ("background", w.HANDLE),
                    ("menu", w.LPCWSTR), ("className", w.LPCWSTR)]

    user.DefWindowProcW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
    user.DefWindowProcW.restype = c.c_ssize_t
    user.CreateWindowExW.restype = w.HWND
    user.BeginPaint.restype = w.HDC
    gdi.CreateSolidBrush.restype = w.HANDLE
    brushes = [gdi.CreateSolidBrush(color) for color in (0x002020E0, 0x0038C040)]

    @proc
    def receive(window, message, wp, lp):
        if message in (15, 791, 792):
            paint = c.create_string_buffer(160)
            dc = user.BeginPaint(w.HWND(window), paint) if message == 15 else wp
            state = phase[0]
            for side in (0, 1):
                rect = w.RECT(side*160, 0, side*160+160, 160)
                user.FillRect(w.HDC(dc), c.byref(rect), w.HANDLE(brushes[side ^ state]))
            if message == 15:
                user.EndPaint(w.HWND(window), paint)
                gdi.GdiFlush()
                painted[state].set()
            return 0
        if message == 2:
            user.PostQuitMessage(0)
            return 0
        return user.DefWindowProcW(window, message, wp, lp)

    canvas = WindowClass()
    canvas.callback = receive
    canvas.className = title
    require(user.RegisterClassW(c.byref(canvas)), "Could not create test window class")
    hwnd = user.CreateWindowExW(0x08000000, title, title, 0x80000000, 80, 60, 320, 160, 0, 0, 0, None)
    require(hwnd, "Private test window unavailable")
    user.ShowWindow(w.HWND(hwnd), 4)
    user.UpdateWindow(w.HWND(hwnd))
    identity.append(hwnd)
    ready.set()
    msg = w.MSG()
    while user.GetMessageW(c.byref(msg), 0, 0, 0) > 0:
        user.TranslateMessage(c.byref(msg))
        user.DispatchMessageW(c.byref(msg))
    for brush in brushes:
        gdi.DeleteObject(w.HANDLE(brush))


def samples(raw):
    return [list(raw[(80*320+x)*4:(80*320+x)*4+3][::-1]) for x in (80, 240)]


def colors(frame, phase):
    red, green = samples(frame)[::(-1 if phase else 1)]
    require(red[0] > 190 and max(red[1:]) < 75 and green[1] > 158 and max(green[0], green[2]) < 97,
            f"Unexpected window pixels {red}, {green}")


def capture(folder, env, report):
    title = "FlyPin-Fixture-" + uuid.uuid4().hex
    identity, phase = [], [0]
    ready = threading.Event()
    painted = [threading.Event(), threading.Event()]
    thread = threading.Thread(target=private_window, args=(title, ready, identity, phase, painted), daemon=True)
    thread.start()
    require(ready.wait(4), "Fixture did not start")
    hwnd = identity[0]
    source = sp.Popen([str(folder / "FlyPin.exe"), "--live-window-worker"], cwd=folder, env=env,
                      stdin=sp.PIPE, stdout=sp.PIPE, stderr=sp.PIPE, creationflags=sp.CREATE_NO_WINDOW)
    deadline = threading.Timer(11, source.kill)
    deadline.start()
    try:
        def read(count):
            data = source.stdout.read(count)
            require(len(data) == count, "Window worker ended early")
            return data

        length, = struct.unpack("<i", read(4))
        require(0 < length < 32768, "Invalid private window list")
        labels = json.loads(read(length))
        ids = [i for i, text in enumerate(labels) if text == title + "   ·   320 × 160"]
        require(len(ids) == 1, "Private window not found")
        source.stdin.write(f"{ids[0]}\n".encode("ascii"))
        outputs = []
        for step in (0, 1):
            phase[0] = step
            # UpdateWindow alone can leave the previous composition available
            # to PrintWindow. Wait for this phase's own paint before requesting
            # the frame, just as FlyPin's review path waits for the source.
            require(c.windll.user32.InvalidateRect(w.HWND(hwnd), None, False), "Could not invalidate test window")
            require(painted[step].wait(1.5), f"Missing paint for colour phase {step}")
            time.sleep(0.15)
            source.stdin.write(b"frame-source\n")
            source.stdin.flush()
            require(struct.unpack("<ii", read(8)) == (320, 160), "Unexpected dimensions")
            data = read(320 * 160 * 4)
            handle, pid, _ = struct.unpack("<qII", read(16))
            require(handle == hwnd and pid == os.getpid(), "Not the generated source")
            report.setdefault("observed", []).append({"phase": step, "pixels": samples(data)})
            colors(data, step)
            outputs.append(data)
        source.stdin.close()
        require(source.wait(timeout=3) == 0, "Window worker failed")
        report["window"] = {"worker": source.pid, "source": os.getpid(), "samples": list(map(samples, outputs))}
        return outputs
    finally:
        deadline.cancel()
        if source.poll() is None:
            source.kill()
            source.wait(timeout=3)
        c.windll.user32.PostMessageW(w.HWND(hwnd), 16, 0, 0)
        thread.join(2)


def exercise(folder, out, report):
    env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR") if k in os.environ}
    temp = folder / "env/temp"
    temp.mkdir(exist_ok=True)
    require(temp.resolve() == temp, "No redirected temp")
    work = temp / ("test-" + uuid.uuid4().hex)
    work.mkdir()
    env.update(PATH="", TEMP=str(work), TMP=str(work), DOTNET_CLI_TELEMETRY_OPTOUT="1")
    frames = capture(folder, env, report)

    def call(args, data=b""):
        completed = sp.run(list(map(str, args)), cwd=work, env=env, input=data, capture_output=True,
                           timeout=12, creationflags=sp.CREATE_NO_WINDOW)
        if completed.returncode:
            raise RuntimeError(f"{Path(args[0]).name}: {completed.returncode}: " +
                               (completed.stderr + completed.stdout[:240]).decode("utf-8", "replace")[:540])
        return completed.stdout

    ff = [folder / "env/bin/ffmpeg.exe", "-nostdin", "-n", "-v", "error"]
    (work / "format.txt").write_bytes(b"ffv1-12-pcm48-mono")
    (work / "size.txt").write_bytes(b"320x160")
    for i, pixels in enumerate(frames):
        name = "clip-000000-0000000012.mkv" if i == 0 else "pending-000001-" + uuid.uuid4().hex + ".part.mkv"
        call([*ff, "-f", "rawvideo", "-pix_fmt", "bgr0", "-s", "320x160", "-r", "12", "-i", "pipe:0",
              "-f", "lavfi", "-i", f"sine=frequency={800+i*400}:sample_rate=48000:duration=1", "-c:v", "ffv1",
              "-pix_fmt", "yuv420p", "-c:a", "pcm_s16le", name], pixels * 12)
    worker = folder / "env/recorder/FlyPin.Recording.exe"
    output = call([worker, work, "False", "--restore", "--region", "0", "0", "320", "160"],
                  b"recover\nexport\nquit\n").decode().splitlines()
    require(output == ["READY 1 12 1", "RECOVERED 2 24", "EXPORTED 24"], str(output))
    report["protocol"] = output
    movie = work / "output.mp4"
    raw = call([*ff, "-i", movie, "-an", "-fps_mode", "passthrough", "-pix_fmt", "bgr0", "-f", "rawvideo", "pipe:1"])
    stride = 320 * 160 * 4
    require(len(raw) == stride * 24, "Frame count")
    for index in range(24):
        colors(raw[index*stride:(index+1)*stride], int(index >= 12))
    mono = array.array("h", call([*ff, "-i", movie, "-vn", "-ar", "48000", "-ac", "1", "-f", "s16le", "pipe:1"]))
    require(abs(len(mono)-96000) < 2400, "Unexpected audio length")
    peaks = []
    for offset in (12000, 60000):
        peaks.append([round(2 * abs(sum(mono[offset+n] * math.sin(math.tau * freq * n / 48000)
                                       for n in range(4800))) / 4800) for freq in (800, 1200)])
    require(peaks[0][0] > 2500 and peaks[1][1] > 2500 and peaks[0][1] < 150 and peaks[1][0] < 150, str(peaks))
    shutil.copyfile(movie, out / "output.mp4")
    report.update(frames=24, audioSamples=len(mono), levels=peaks, temp=str(work), movie=digest(movie))


def main():
    isolated()
    label, kind, name = sys.argv[1:]
    require(re.fullmatch(r"w[0-9]{3}", label) and kind in ("edge", "installed") and
            re.fullmatch(r"increment-\d+[a-z0-9]*-package-frames", name), "Expected a parity test directory")
    base = Path(__file__).resolve().parents[2] / "artifacts/verification/restore101"
    build = base / ("win-" + label)
    package = Path((build / "path.txt").read_text(encoding="utf8").strip())
    require(package.resolve() == Path(os.environ["TEMP"]).resolve() / ("FlyPin-restore101-win-" + label), "Build root")
    folder = package / ("tray-return/应用 程序" if kind == "edge" else "isolated-test/安装 副本")
    require(folder.resolve() == folder and folder.is_dir(), "No redirected copies")
    if kind == "installed":
        require((folder / ".flypin-desktop-install").read_bytes() == b"isolated", "Only /NOREG test copies")
    delta = json.loads((build / "payload-delta.json").read_bytes())["portable"]["changed"]
    manifest = json.loads((folder / "env/runtime-manifest.json").read_bytes())
    expected = {k: v[1] for k, v in delta.items()}
    expected.update({f["path"]: f["sha256"] for f in manifest["files"]})
    out = base / name
    out.mkdir()
    info = {"folder": str(folder), "source": kind, "path": "", "executables": []}
    try:
        for file in ("FlyPin.exe", "FlyPin.Save.dll", "env/bin/ffmpeg.exe", "env/recorder/FlyPin.Recording.exe",
                     "env/recorder/FlyPin.Recording.dll", "env/runtime-manifest.json"):
            path = folder / file
            require(path.resolve() == path and digest(path) == expected[file], "Unexpected local file " + file)
            tagged = "ZoneId=3" in zone(path).splitlines()
            require(kind != "edge" or tagged, "Missing browser metadata on " + file)
            info["executables"].append({"path": str(path), "sha256": expected[file], "zone3": tagged})
        exercise(folder, out, info)
        (out / "checks.txt").write_text("F11-02/04 F12-02 Packaged window capture and offline repair " + kind +
                                       ", 24 frames with colour transition and fixture tones, no physical devices.\nPASS\n")
    except Exception:
        (out / "error.txt").write_text(traceback.format_exc(), encoding="utf8")
        raise
    finally:
        (out / "protocol.json").write_text(json.dumps(info, indent=2), encoding="utf8")


if __name__ == "__main__":
    main()
