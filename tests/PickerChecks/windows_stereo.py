"""Windows diagnostics only. Generated video and tones, no desktop or physical input."""
from array import array
import cmath
from concurrent.futures import ThreadPoolExecutor
import json
import math
import os
from pathlib import Path
import subprocess as sp
import sys
import tempfile
import time


assert __debug__ and sys.platform == "win32"
root = Path(__file__).resolve().parents[2] / "artifacts/verification/restore101/windows-stereo"
worker = root / "env/recorder/FlyPin.Recording.exe"
encoder = root / "env/bin/ffmpeg.exe"
probe = root / "env/bin/ffprobe.exe"
assert worker.is_file() and encoder.is_file() and probe.is_file()
output = Path(tempfile.mkdtemp(prefix="tones-", dir=root))
print(output, flush=True)


def report(message):
    with (output / "checks.txt").open("a", encoding="utf8") as f:
        print(message, file=f)
    print(message, flush=True)


def record(mode, switch):
    session = output / mode
    env = dict(os.environ, FLYPIN_TEST_STEREO="mic" if mode == "mic" else "1", PATH="")
    command = [worker, session, "False", "--windows-pattern", "--" + mode,
               "--region", "0", "0", "320", "160"]
    ends = [0]
    with ThreadPoolExecutor(1) as pool, (output / (mode + ".log")).open("w") as log, sp.Popen(
            command, cwd=output, env=env, stdin=sp.PIPE, stdout=sp.PIPE, stderr=log, text=True) as proc:
        def expect(prefix, action=None):
            if action:
                print(action, file=proc.stdin, flush=True)
            line = pool.submit(proc.stdout.readline).result(timeout=18).strip()
            assert line.startswith(prefix), (mode, prefix, line, proc.poll())
            return line
        try:
            expect("READY 0 0 0")
            for i in range(3 if switch else 1):
                if i:
                    expect("MUTED" if i == 1 else "UNMUTED", "mute" if i == 1 else "unmute")
                expect("RECORDING", "start")
                time.sleep(1.35)
                frames = int(expect(f"PAUSED {i+1} ", "pause").split()[2])
                assert frames >= ends[-1] + 12
                ends.append(frames)
            expect(f"EXPORTED {frames}", "export")
            print("quit", file=proc.stdin, flush=True)
            assert proc.wait(timeout=12) == 0
        finally:
            if proc.poll() is None:
                proc.kill()
    assert (session / "format.txt").read_text() == "ffv1-12-pcm48-stereo"
    clips = sorted(session.glob("clip-*.mkv"))
    assert len(clips) == len(ends) - 1
    for i, clip in enumerate(clips):
        inspect(mode, clip, [(i, 0, ends[i+1] - ends[i])])
    inspect(mode, session / "output.mp4", [(i, a, b) for i, (a, b) in enumerate(zip(ends, ends[1:]))])


# Forty complete 400-Hz cycles per window. Measure each side independently
# and retain complex phase so duplicated mono cannot pass as stereo.
bins = {hz: [cmath.exp(-1j * math.tau * hz * n / 48000) for n in range(4800)]
        for hz in (400, 800, 1200, 1600)}


def inspect(mode, movie, parts):
    data = json.loads(sp.check_output([probe, "-v", "error", "-show_streams", "-of", "json", movie],
                                     timeout=8))
    track, = [s for s in data["streams"] if s["codec_type"] == "audio"]
    raw = movie.suffix == ".mkv"
    assert track["channels"] == 2 and track["sample_rate"] == "48000"
    assert track["codec_name"] == ("pcm_s16le" if raw else "aac")
    pcm = array("h", sp.check_output([encoder, "-v", "error", "-nostdin", "-i", movie,
                                     "-map", "0:a:0", "-f", "s16le", "pipe:1"], timeout=10))
    assert abs(len(pcm) - parts[-1][2] * 8000) <= (0 if raw else 2048)
    for i, a, b in parts:
        windows = []
        for start in range(a * 4000 + 6000, b * 4000 - 10000, 4800):
            channels = [pcm[2*start+c:2*(start+4800):2] for c in (0, 1)]
            anti, left, mic, right = [
                [sum(v*r for v, r in zip(ch, ref))/2400 for ch in channels] for ref in bins.values()]
            level = 6553 if mode == "mix" else 13106
            detail = [[round(abs(v)) for v in pair] for pair in (anti, left, mic, right)]
            assert min(abs(left[0]), abs(right[1])) > level * .80, (movie, start, detail)
            assert max(abs(left[1]), abs(right[0])) < level * .08, (movie, start, detail)
            assert min(map(abs, anti)) > level * .38 and abs(sum(anti)) < level * .10, (movie, start, detail)
            if mode == "mix" and i != 1:
                assert min(map(abs, mic)) > level * .80 and abs(mic[0]-mic[1]) < level * .10, detail
            else:
                assert max(map(abs, mic)) < level * .08, detail
            windows.append(detail)
        assert windows
        report(f"{mode} {movie.name} segment {i} frames {b-a} stereo 48000 Hz, "
               f"{len(windows)} windows passed, 400 opposite / 800 L / 1200 mono mic / 1600 R {windows[0]}")


record("mix", True)
record("mic", False)
record("monitor", False)
report("PASS")
