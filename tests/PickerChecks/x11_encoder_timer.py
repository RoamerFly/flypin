#!/usr/bin/python3 -I
"""Arm only the private Xvfb staging encoder, preserving the real FFmpeg argv."""
from pathlib import Path
import os
import signal
import sys


workspace=Path(os.environ["GITHUB_WORKSPACE"])
base=Path(__file__).resolve().parent
binary=base/"ffmpeg-original"
assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
assert base==workspace/"artifacts/checks/bin/FlyPin.Save/release/env/bin"
assert binary.is_file() and not binary.is_symlink()
target=Path(sys.argv[-1])
case=os.getenv("FLYPIN_CHECK_INCREMENT")
if case in ("capture-x11-encoder","capture-x11-encoder-quick") and "x11grab" in sys.argv and "ffv1" in sys.argv:
    assert os.getenv("FLYPIN_XVFB")=="1" and "xvfb-run." in os.environ["XAUTHORITY"]
    folder="录屏 输出" if case.endswith("-quick") else "env/temp"
    assert target.parent.parent==workspace/"artifacts/parity/x11"/case/folder
    assert target.parent.name.startswith(".FlyPin-") and target.match("pending-*.part.mkv")
    (target.parent.parent/("armed-"+target.name)).touch(exist_ok=False)
    # execv preserves ITIMER_REAL. No other process receives a signal.
    signal.signal(signal.SIGALRM,signal.SIG_DFL)
    signal.setitimer(signal.ITIMER_REAL,3.2)
os.execv(binary,[str(binary),*sys.argv[1:]])
