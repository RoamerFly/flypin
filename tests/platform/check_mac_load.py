"""Repeat window capture while another process encodes a synthetic HD video."""
from pathlib import Path
import os
import subprocess as sp
import sys
import tempfile
import time

from check_record import verify


def frames(log):
    # Ignore an incomplete progress block while the encoder is appending.
    if not log.exists():
        return 0
    lines = log.read_text().split("progress=")[:-1]
    return max((int(line[6:]) for block in lines for line in block.splitlines()
                if line.startswith("frame=")), default=0)


def run(ffmpeg, recorder):
    with tempfile.TemporaryDirectory() as work:
        root = Path(work)
        progress = root / "encode.log"
        with sp.Popen([ffmpeg, "-nostdin", "-v", "error", "-progress", str(progress),
                       "-stats_period", "0.25", "-re", "-f", "lavfi", "-i",
                       "testsrc2=size=1280x720:rate=30", "-t", "90",
                       "-c:v", "libx264", "-threads", "2", "-preset", "veryfast",
                       "-f", "null", "-"]) as encoder:
            try:
                deadline = time.monotonic() + 12
                while frames(progress) < 10:
                    if encoder.poll() is not None or time.monotonic() >= deadline:
                        raise RuntimeError("Concurrent video encoder did not start")
                    time.sleep(.1)
                for attempt in range(1, 4):
                    path = root / f"loaded-{attempt}.mp4"
                    before = frames(progress)
                    begin = time.monotonic()
                    sp.run([recorder, path], timeout=20, check=True)
                    elapsed = time.monotonic() - begin
                    encoded = frames(progress) - before
                    print("P05 concurrent HD encode", attempt, "frames", encoded,
                          "elapsed", round(elapsed, 3), flush=True)
                    assert encoder.poll() is None and encoded >= 30
                    verify(ffmpeg, path, audio=False, tail=True)
            finally:
                if encoder.poll() is None:
                    encoder.terminate()
                    try:
                        encoder.wait(4)
                    except sp.TimeoutExpired:
                        encoder.kill()
    print("P05 PASS 3 captures under concurrent HD encoding")


if __name__ == "__main__":
    if sys.platform != "darwin" or not os.getenv("GITHUB_ACTIONS"):
        sys.exit(2)
    run(*sys.argv[1:])
