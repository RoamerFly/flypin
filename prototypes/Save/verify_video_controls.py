"""Exercise pause, bidirectional seek and background playback on a private Edge video."""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile
import time
import tkinter as tk

from PIL import Image
from compare_edge_capture import cover, reveal
from verify_edge_video import PAGE, clip, now
from verify_live_edge import source, title, u

SCRIPT = """
let step='start', tick=0;
const delay=ms=>new Promise(resolve=>setTimeout(resolve, ms));
async function seek(seconds, name){
  step='seeking';
  const done=new Promise(resolve=>v.addEventListener('seeked',resolve,{once:true}));
  v.currentTime=seconds;
  await done;
  step=name;
  await delay(2400);
}
async function controls(){
  while(v.currentTime<5.05) await delay(25);
  v.pause();
  step='paused';
  await delay(2400);
  await seek(12.9,'forward');
  await seek(7.5,'backward');
  await v.play();
  step='playing';
}
controls();
"""
CONTROL_PAGE = PAGE.replace("let presented=0;", "let presented=0;" + SCRIPT).replace(
    "presented+' '+document.visibilityState;", "presented+' '+document.visibilityState+' '+step+' '+Number(v.paused)+' '+(++tick)+' '+v.getVideoPlaybackQuality().totalVideoFrames;")


def read(window, token):
    label = title(window)
    if token not in label:
        raise RuntimeError("Window title changed unexpectedly")
    _, pos, frames, visibility, step, paused, tick, total, *_ = label.split(token)[1].split()
    return now(), int(pos), int(frames), visibility, step, int(paused), int(tick), int(total)


def wait_for(root, app, window, token, step, seconds):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        root.update()
        if app.poll() is not None:
            raise RuntimeError("Pin stopped before " + step)
        if read(window, token)[4] == step:
            return
        time.sleep(.04)
    raise RuntimeError("Missed " + step)


def record(root, app, window, token, seconds):
    samples = []
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        root.update()
        if app.poll() is not None:
            raise RuntimeError("Unexpected pin termination")
        samples.append(read(window, token))
        time.sleep(.05)
    return samples


def verify(output, spans):
    colors = {int(t): (color, pixel) for t, color, pixel in
              (row.split(",") for row in (output / "pin.csv").read_text().splitlines())}
    counts = [tuple(map(int, row.split(","))) for row in (output / "updates.csv").read_text().splitlines()]
    failed = []
    for stage, rows in spans.items():
        if not rows:
            raise RuntimeError("Missing stage " + stage)
        # Exclude command delivery and the first paint after each seek.
        rows = [s for s in rows if s[0] >= rows[0][0]+450]
        if not rows:
            raise RuntimeError("No stable interval in " + stage)
        points = [(t, r, d) for t, r, d in counts if rows[0][0] <= t <= rows[-1][0]]
        if len(points) < 8:
            raise RuntimeError("Too few pin samples during " + stage)
        samples = [colors[t][0] for t, _, _ in points]
        values = sorted(set(colors[t][1] for t, _, _ in points))[:8]
        transitions = sum(a != b for a, b in zip(samples, samples[1:]))
        replacements = points[-1][1] - points[0][1]
        duplicates = points[-1][2] - points[0][2]
        pos = rows[0][1]
        elapsed = rows[-1][1]-pos
        frames = rows[-1][2]-rows[0][2]
        states = {r[3] for r in rows}
        paused = {r[5] for r in rows}
        print(stage, sorted(states), "paused", sorted(paused), "ticks", rows[-1][6]-rows[0][6],
              "total frame delta", rows[-1][7]-rows[0][7], "start(ms)", pos, "advance(ms)", elapsed, "presented", frames,
              "first pixels", values, "changes", transitions, "replaced", replacements, "skipped", duplicates)
        ok = "other" not in samples
        if stage in ("paused", "forward", "backward"):
            ok &= states == {"visible"} and paused == {1} and elapsed == frames == 0
            ok &= replacements == 0 and duplicates >= 6 and transitions == 0
            if stage == "paused":
                ok &= 5050 <= pos < 5400 and set(samples) == {"blue"}
            else:
                expected = 12900 if stage == "forward" else 7500
                ok &= abs(pos - expected) < 40 and set(samples) == ({"green"} if stage == "forward" else {"blue"})
        else:
            ok &= states == ({"hidden"} if stage == "hidden" else {"visible"})
            ok &= paused == {0} and elapsed > 2100 and frames >= 30 and transitions >= 3
        if not ok:
            failed.append(stage)
    if failed:
        raise RuntimeError("Unverified video stages: " + ", ".join(failed))
    print("PASS pause, seek, resume, frame reuse and freeze")


def exercise(exe, root, folder, video, background, software):
    sample = folder / "sample.png"
    output = folder / "results"
    Image.new("RGB", (32, 32)).save(sample)
    with source(CONTROL_PAGE, video, software) as (window, token):
        u.ShowWindow(window, 6)
        time.sleep(.25)
        u.ShowWindow(window, 9)
        reveal(root, window)
        env = dict(os.environ, FLYPIN_LIVE_FIXTURE=token.removeprefix("FlyPin-Edge-"), FLYPIN_EDGE_VIDEO="1")
        app = subprocess.Popen([exe, "--win-live-smoke", sample, output], env=env)
        try:
            params = root, app, window, token
            spans = {}
            for step in ("paused", "forward", "backward", "playing"):
                wait_for(*params, step, 9)
                spans[step] = record(*params, 1.95 if step != "playing" else 4.1)
            if background:
                cover(root, window)
                spans["hidden"] = record(*params, 5.3)
                reveal(root, window)
                spans["recovered"] = record(*params, 4.1)
            (output / "stop").touch()
            if app.wait(timeout=6) != 0:
                raise RuntimeError("Editor did not freeze the live pin")
            verify(output, spans)
        finally:
            if app.poll() is None:
                app.kill()
                app.wait(timeout=5)
            if (output / "failure.txt").exists():
                print((output / "failure.txt").read_text(encoding="utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("--background", action="store_true")
    parser.add_argument("--software", action="store_true")
    args = parser.parse_args()
    desktop = tk.Tk()
    desktop.withdraw()
    try:
        with tempfile.TemporaryDirectory(prefix="FlyPinSeek-") as tmp:
            folder = Path(tmp)
            video = folder / "clip.mp4"
            clip(video)
            exercise(args.exe.resolve(strict=True), desktop, folder, video, args.background, args.software)
    finally:
        desktop.destroy()
