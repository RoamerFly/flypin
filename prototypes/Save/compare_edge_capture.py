"""Compare independent Windows capture paths on one generated Edge window."""
import argparse
from contextlib import contextmanager
from pathlib import Path
import subprocess
import threading
import time
import tkinter as tk

from verify_live_edge import frame, send, source, title, u, worker


@contextmanager
def graphics_capture(probe, handle, token):
    proc = subprocess.Popen([probe, str(handle), token.removeprefix("FlyPin-Edge-")],
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    watchdog = threading.Timer(70, proc.kill)
    watchdog.start()
    try:
        status = proc.stdout.readline().decode().strip()
        if not status.startswith("ready "):
            raise RuntimeError(f"WGC unavailable, exit {proc.wait(timeout=3)}")
        print("WGC", status)
        yield proc
    finally:
        proc.stdin.close()
        try:
            proc.wait(timeout=3)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()
            raise
        finally:
            watchdog.cancel()
            proc.stdout.close()
        if proc.returncode:
            raise RuntimeError(f"WGC error {proc.returncode}")


def sample(root, window, token, proc, crop, stage, duration, probe=None):
    states, counters = set(), set()
    traces = {"PrintWindow": []}
    if probe:
        traces["WGC"] = []
    end = time.monotonic() + duration
    while time.monotonic() < end:
        root.update()
        label = title(window)
        if token not in label:
            raise RuntimeError("Source changed")
        _, count, state, *_ = label.split(token)[1].split()
        counters.add(int(count))
        states.add(state)
        if probe:
            send(probe, "sample")
            response = probe.stdout.readline().decode().strip()
            if response not in ("blue", "green", "other", "none"):
                raise RuntimeError("Invalid WGC response")
            traces["WGC"].append(response)
        image = frame(proc, crop)
        if image.size != (96, 64):
            raise RuntimeError("Unexpected crop")
        color = "other"
        for name, rgb in (("green", (0, 255, 0)), ("blue", (0, 0, 255))):
            if all(abs(bound - target) <= 12 for pair, target in zip(image.getextrema(), rgb) for bound in pair):
                color = name
        traces["PrintWindow"].append(color)
        time.sleep(.12)
    print(stage, "states", sorted(states), "counters", len(counters))
    results = {}
    for name, trace in traces.items():
        valid = [value for value in trace if value in ("green", "blue")]
        changes = sum(a != b for a, b in zip(valid, valid[1:]))
        print(name, "samples", len(trace), "missing", trace.count("none"),
              "other", trace.count("other"), "transitions", changes)
        results[name] = changes >= 3
    return states, results


def cover(root, window):
    root.overrideredirect(True)
    root.attributes("-topmost", True)
    root.geometry("940x690+60+60")
    root.deiconify()
    root.update()
    time.sleep(1.0)
    root.withdraw()
    root.overrideredirect(False)
    root.attributes("-topmost", False)
    root.title("FlyPin comparison cover")
    root.geometry("1100x820+50+50")
    root.configure(background="yellow")
    root.deiconify()
    root.update()
    u.SetWindowPos(window, -2, 0, 0, 0, 0, 0x13)
    root.lift()
    root.focus_force()
    root.update()
    if not u.SetWindowPos(window, 1, 0, 0, 0, 0, 0x13):
        raise RuntimeError("Could not move fixture behind cover")
    for _ in range(120):
        root.update()
        if " hidden" in title(window):
            time.sleep(.7)
            return
        time.sleep(.1)
    print("UNTESTED Edge did not become hidden")


def reveal(root, window):
    root.withdraw()
    root.update()
    if not u.SetWindowPos(window, -1, 80, 80, 0, 0, 1):
        raise RuntimeError("Could not position fixture")
    for _ in range(100):
        root.update()
        time.sleep(.1)
        if " visible" in title(window):
            time.sleep(.8)
            return
    print("UNTESTED Edge did not become visible")


def compare(exe, probe, root, window, token):
    u.ShowWindow(window, 6)
    time.sleep(.35)
    u.ShowWindow(window, 9)
    reveal(root, window)
    with worker(exe, token) as proc:
        width, height = frame(proc).size
        crop = f"area {width//2-48} {height//2-32} 96 64"
        print(width, height, "WebGL2" if "WebGL2" in title(window) else "2D")
        args = root, window, token, proc, crop
        _, initial = sample(*args, "foreground", 3.8)
        cover(root, window)
        before, baseline = sample(*args, "background before WGC", 5)
        with graphics_capture(probe, window, token) as wgc:
            time.sleep(.6)
            during, dual = sample(*args, "background with WGC", 6, wgc)
            reveal(root, window)
            _, restored = sample(*args, "foreground with WGC", 4, wgc)
            cover(root, window)
            after, repeat = sample(*args, "covered again with WGC", 5, wgc)
    if not all(initial.values()) or not all(restored.values()):
        raise RuntimeError("Visible control failed")
    if any(stage != {"hidden"} for stage in (before, during, after)):
        raise RuntimeError("UNTESTED visibility changed during comparison")
    if not dual["WGC"] or not repeat["WGC"]:
        raise RuntimeError("WGC did not sustain hidden page updates")
    print("PASS WGC hidden refresh. PrintWindow baseline", baseline["PrintWindow"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("probe", type=Path)
    args = parser.parse_args()
    desktop = tk.Tk()
    desktop.withdraw()
    try:
        with source() as (window, token):
            compare(args.exe.resolve(strict=True), args.probe.resolve(strict=True), desktop, window, token)
    finally:
        desktop.destroy()
