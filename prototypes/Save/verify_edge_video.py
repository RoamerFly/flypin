"""Compare actual Edge H.264 playback, GPU decode counters and FlyPin live PNGs."""
import argparse
import ctypes as c
from ctypes import wintypes as w
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import tkinter as tk

from PIL import Image

from verify_live_edge import source, title, u

PAGE = """<!doctype html><meta charset=utf-8><title>TOKEN H264 0 0 loading</title>
<style>*{margin:0}video{display:block;width:100vw;height:100vh;object-fit:fill}</style>
<video muted autoplay playsinline src="sample.mp4"></video>
<script>
const v=document.querySelector("video");
let presented=0;
function draw(now,info){
  presented=info.presentedFrames;
  v.requestVideoFrameCallback(draw);
}
v.requestVideoFrameCallback(draw);
setInterval(()=>{
  document.title='TOKEN H264 '+Math.round(v.currentTime*1000)+' '+
    presented+' '+document.visibilityState;
},100);
</script>"""

# Scope the raw VideoDecode counter to direct GPU children of the private Edge instance.
COUNTERS = r"""
$ErrorActionPreference='Stop'
$browser=[int]$env:FLYPIN_TEST_EDGE_PID
$gpu=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$browser AND Name='msedge.exe'" |
    Where-Object { $_.CommandLine -match '--type=gpu-process' } | ForEach-Object { $_.ProcessId })
if ($gpu.Count -ne 1) { throw 'Expected one Edge GPU process' }
$rows=@(Get-CimInstance Win32_PerfRawData_GPUPerformanceCounters_GPUEngine |
    Where-Object { $_.Name -like "pid_$($gpu[0])_*_engtype_VideoDecode" })
if (!$rows.Count) { throw 'No GPU VideoDecode counters for this Edge process' }
$values=@{}
foreach ($row in $rows) { $values[$row.Name]=[long]$row.RunningTime }
$values | ConvertTo-Json -Compress
"""


def counters(pid):
    raw = subprocess.check_output(["pwsh", "-NoProfile", "-NonInteractive", "-Command", COUNTERS],
                                  env=dict(os.environ, FLYPIN_TEST_EDGE_PID=str(pid)),
                                  timeout=12, creationflags=subprocess.CREATE_NO_WINDOW)
    return json.loads(raw)


def clip(path):
    # A real moving background, with a wide central patch flipping every 18 frames.
    subprocess.run(["ffmpeg", "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i",
                    "testsrc2=size=1280x720:rate=30:duration=45", "-vf",
                    "drawbox=x=256:y=120:w=768:h=480:c=lime:t=fill,"
                    "drawbox=x=256:y=120:w=768:h=480:c=blue:t=fill:enable='lt(mod(n,36),18)',"
                    "scale=in_color_matrix=bt601:out_color_matrix=bt709",
                    "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
                    "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "ultrafast",
                    "-threads", "4", "-crf", "20", path], check=True, timeout=60)


def now():
    return time.time_ns() // 1000000


def observe(root, app, window, token, stage, corners=()):
    start = now()
    end = time.monotonic() + 4.2
    samples = []
    while time.monotonic() < end:
        root.update()
        if app.poll() is not None:
            raise RuntimeError("FlyPin ended before " + stage)
        if any(u.WindowFromPoint(w.POINT(x, y)) != root.winfo_id() for x, y in corners):
            raise RuntimeError("Test overlay did not cover selection")
        label = title(window)
        if token not in label:
            raise RuntimeError("Wrong source")
        _, pos, count, state, *_ = label.split(token)[1].split()
        samples.append((int(pos), int(count), state))
        time.sleep(.08)
    elapsed = samples[-1][0] - samples[0][0]
    frames = samples[-1][1] - samples[0][1]
    states = sorted(set(s[2] for s in samples))
    print(stage, "playback ms", elapsed, "presented frames delta", frames, "page", states)
    return stage, start, now(), elapsed, frames, states


def verify(directory, spans):
    raw = [line.split(",") for line in (directory / "pin.csv").read_text().splitlines()]
    trace = [(int(t), color) for t, color, pixel in raw]
    print("pin colors", sorted(set(pixel for _, _, pixel in raw))[:12])
    for stage, start, end, elapsed, frames, states in spans:
        colors = [color for t, color in trace if start <= t < end]
        transitions = sum(a != b for a, b in zip(colors, colors[1:]))
        print(stage, "PNG samples", len(colors), "transitions", transitions, "invalid", colors.count("other"))
        if elapsed < 3000 or frames < 30 or states != ["visible"]:
            raise RuntimeError("Video playback control failed during " + stage)
        if len(colors) < 15 or "other" in colors or transitions < 4:
            raise RuntimeError("Video pin did not sustain updates during " + stage)
    with Image.open(directory / "frozen.png") as png:
        if png.size != (96, 64):
            raise ValueError("Wrong frozen size")
        limits = png.convert("RGB").getextrema()
        if not any(all(abs(v - expected) <= 24 for pair, expected in zip(limits, color) for v in pair)
                   for color in ((0, 255, 0), (0, 0, 255))):
            raise ValueError("Invalid frozen pixels")
    print("PASS actual live pin, full selection covered, uncover and F freeze")


def exercise(exe, folder, video, software, root):
    sample = folder / "sample.png"
    Image.new("RGB", (32, 32)).save(sample)
    output = folder / ("software" if software else "default")
    print("Edge", output.name)
    with source(PAGE, video, software) as (window, token), ThreadPoolExecutor(max_workers=1) as pool:
        pid = w.DWORD()
        u.GetWindowThreadProcessId(window, c.byref(pid))
        u.ShowWindow(window, 6)
        time.sleep(.3)
        u.ShowWindow(window, 9)
        if not u.SetWindowPos(window, -1, 80, 80, 0, 0, 1):
            raise RuntimeError("Failed to position Edge")
        for _ in range(80):
            root.update()
            time.sleep(.1)
            label = title(window).split(token)[-1].split()
            if len(label) >= 4 and label[2].isdigit() and int(label[2]) > 4 and label[3] == 'visible':
                break
        else:
            raise RuntimeError("No presented H264 frames in visible Edge window")
        rect = w.RECT()
        if not u.GetWindowRect(window, c.byref(rect)):
            raise RuntimeError("Missing Edge window")
        u.GetDpiForWindow.argtypes = [w.HWND]
        print("DPI", u.GetDpiForWindow(window), "monitors", u.GetSystemMetrics(80))
        before = pool.submit(counters, pid.value)
        env = dict(os.environ, FLYPIN_LIVE_FIXTURE=token.removeprefix("FlyPin-Edge-"), FLYPIN_EDGE_VIDEO="1")
        app = subprocess.Popen([exe, "--win-live-smoke", sample, output], env=env)
        try:
            deadline = time.monotonic() + 12
            while not (output / "ready").exists():
                if app.poll() is not None or time.monotonic() >= deadline:
                    raise RuntimeError("Live pin not ready")
                root.update()
                time.sleep(.05)
            params = root, app, window, token
            spans = [observe(*params, "visible")]
            x, y = (rect.left+rect.right)//2, (rect.top+rect.bottom)//2
            root.overrideredirect(True)
            root.attributes("-topmost", True)
            root.geometry(f"280x180+{x-140}+{y-90}")
            root.configure(background="yellow")
            root.deiconify()
            root.lift()
            root.update()
            u.GetAncestor.argtypes = [w.HWND, w.UINT]
            u.GetAncestor.restype = w.HWND
            overlay = u.GetAncestor(root.winfo_id(), 2)
            if not overlay or not u.SetWindowPos(overlay, -1, x-140, y-90, 280, 180, 0x50):
                raise RuntimeError("Unable to position test cover")
            root.update()
            time.sleep(.4)
            corners = [(x+dx, y+dy) for dx in (-48, 47) for dy in (-32, 31)]
            spans.append(observe(*params, "covered", corners))
            root.withdraw()
            root.update()
            after = pool.submit(counters, pid.value)
            spans.append(observe(*params, "uncovered"))
            (output / "stop").touch()
            if app.wait(timeout=6) != 0:
                raise RuntimeError("Video smoke failed")

            first, last = before.result(), after.result()
            if first.keys() != last.keys() or any(last[k] < first[k] for k in first):
                raise RuntimeError("GPU counter identity changed")
            delta = sum(last[k] - first[k] for k in first)
            print("GPU VideoDecode RunningTime raw delta", delta)
            verify(output, spans)
            return delta
        finally:
            root.withdraw()
            if app.poll() is None:
                app.kill()
                app.wait(timeout=5)
            if (output / "failure.txt").exists():
                print((output / "failure.txt").read_text(encoding="utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    exe = parser.parse_args().exe.resolve(strict=True)
    desktop = tk.Tk()
    desktop.withdraw()
    try:
        with tempfile.TemporaryDirectory(prefix="FlyPinVideo-") as tmp:
            folder = Path(tmp)
            video = folder / "clip.mp4"
            clip(video)
            default = exercise(exe, folder, video, False, desktop)
            control = exercise(exe, folder, video, True, desktop)
            if default <= 0 or control != 0:
                raise RuntimeError("Hardware decode not independently established")
            print("PASS decode engine active only in default run")
    finally:
        desktop.destroy()
