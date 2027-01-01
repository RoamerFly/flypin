#!/usr/bin/python3 -I
"""Close the private second Quick MP4 encoder before opening its output."""
from pathlib import Path
import os
import sys


base=Path(__file__).resolve().parent
home=Path.home()
assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and os.environ["GITHUB_ACTIONS"]=="true"
assert os.environ["FLYPIN_QUICK_EMPTY"]=="1" and os.environ["FLYPIN_MONITOR_REOPEN"]=="1"
assert base==home/"FlyPin/env/bin" and home.parent==Path(os.environ["RUNNER_TEMP"])
assert home.name.startswith("flypin-weston-") and os.environ["XDG_RUNTIME_DIR"]==str(home)
target=Path(sys.argv[-1])
if target.match("pending-000001-*.part.mkv"):
    assert "ffv1" in sys.argv and "rawvideo" in sys.argv and any(s.startswith("unix:") for s in sys.argv)
    assert target.parent.parent==home and target.parent.name.startswith(".FlyPin-")
    assert target.resolve()==target and not target.exists() and not (home/"monitor.mp4").exists()
    first,=target.parent.glob("clip-000000-*.mkv")
    assert first.stat().st_size>0
    with (home/"quick-empty.txt").open("x") as witness:
        witness.write(first.name)
    sys.exit(1)
binary=base/"ffmpeg-original"
assert binary.is_file() and not binary.is_symlink()
os.execv(binary,[str(binary),*sys.argv[1:]])
