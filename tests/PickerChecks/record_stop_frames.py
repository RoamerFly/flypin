#!/usr/bin/env python3
"""Silent BGR0 input for the isolated Mac stop-to-editor case only."""
import os
from pathlib import Path
import select
import sys
import time


def main():
    odd = os.getenv("FLYPIN_ODD_CAMERA") == "1"
    if odd and os.getenv("FLYPIN_CHECK_INCREMENT") != "capture-retake":
        return 2
    sizes = [(321,181),(321,180),(320,181)] if odd else [(320,180)]
    allowed = [f"0 0 960 540 960 540 40 40 {w} {h} 12".split() for w,h in sizes]
    if (sys.platform != "darwin" or os.getenv("GITHUB_ACTIONS") != "true"
            or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted"
            or os.getenv("FLYPIN_CHECK_INCREMENT") not in ("record-stop","capture-retake","capture-quick")
            or os.getenv("RID") not in ("osx-x64", "osx-arm64")
            or sys.argv[1:] not in allowed):
        return 2

    # Match RecordStopCase. The middle row always identifies this source
    # as 37 in the editor. A small strip changes with the frame clock.
    marker = 37
    case = os.environ["FLYPIN_CHECK_INCREMENT"]
    if case != "record-stop":
        path = Path(os.environ["GITHUB_WORKSPACE"])/"artifacts/parity"/os.environ["RID"]/case/"frame-id"
        marker = int(path.read_text())
        if marker not in (37,42):
            return 2
    width,height = map(int,sys.argv[-3:-1])
    row = b"".join(bytes([232 if (marker >> bit) & 1 else 24]) * 3 + b"\0"
                   for bit in (x * 6 // width for x in range(width)))
    frames = [row * (height-8) + bytes([value, value, value, 0]) * (8 * width)
              for value in (24, 232)]
    start = time.monotonic()
    for n in range(30 * 12):
        sys.stdout.buffer.write(frames[n % 2])
        sys.stdout.buffer.flush()
        wait = max(0.0, start + (n + 1) / 12 - time.monotonic())
        if select.select([sys.stdin], [], [], wait)[0]:
            return 0 if sys.stdin.buffer.readline() == b"q\n" else 3
    return 4


if __name__ == "__main__":
    sys.exit(main())
