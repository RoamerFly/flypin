#!/usr/bin/python3 -I
"""Only the staged child arms a timer, before exec of the original FFmpeg."""
import os
from pathlib import Path
import signal
import sys

base = Path(__file__).resolve().parent
workspace = Path(os.environ["GITHUB_WORKSPACE"]).resolve()
binary = base / "ffmpeg-original"
target = Path(sys.argv[-1])
rid = os.environ["RID"]
assert sys.platform == "darwin" and rid in ("osx-arm64", "osx-x64")
assert os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
assert base == workspace / "artifacts/checks/bin/FlyPin.Save/release/env/bin"
assert binary.is_file() and not binary.is_symlink()
if "ffv1" in sys.argv and target.match("pending-*.part.mkv"):
    assert os.environ.get("FLYPIN_MAC_MULTI_ROUTE") == "encoderchange"
    root = workspace / "artifacts/parity" / rid / "capture-mac-bar-narrow"
    assert target.parent.parent.resolve() == (root if os.getenv("FLYPIN_MAC_QUICK_LOSS") == "1" else root / "env/temp")
    assert target.parent.name.startswith(".FlyPin-") and not target.parent.is_symlink()
    (root / ("armed-" + target.name)).touch(exist_ok=False)
    signal.signal(signal.SIGALRM, signal.SIG_DFL)
    signal.setitimer(signal.ITIMER_REAL, 3.2)
os.execv(binary, [str(binary), *sys.argv[1:]])
