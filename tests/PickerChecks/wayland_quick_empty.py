#!/usr/bin/python3 -I
"""End the private second Quick MP4 segment without a frame acknowledgement."""
from pathlib import Path
import os
import sys


base=Path(__file__).resolve().parent
home=Path.home()
assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and os.environ["GITHUB_ACTIONS"]=="true"
assert os.environ["FLYPIN_QUICK_EMPTY"]=="1" and os.environ["FLYPIN_MONITOR_REOPEN"]=="1"
assert base==home/"FlyPin/env/bin" and home.parent==Path(os.environ["RUNNER_TEMP"])
assert home.name.startswith("flypin-weston-") and os.environ["XDG_RUNTIME_DIR"]==str(home)
binary=base/"ffmpeg-original"
assert binary.is_file() and not binary.is_symlink()
target=Path(sys.argv[-1])
if target.match("pending-000001-*.part.mkv"):
    assert "ffv1" in sys.argv and "rawvideo" in sys.argv and any(s.startswith("unix:") for s in sys.argv)
    assert target.parent.parent==home and target.parent.name.startswith(".FlyPin-")
    assert target.resolve()==target and not target.exists() and not (home/"monitor.mp4").exists()
    first,=target.parent.glob("clip-000000-*.mkv")
    assert first.stat().st_size>0
    with (home/"quick-empty.txt").open("x") as witness:
        witness.write(first.name)
    if os.getenv("FLYPIN_QUICK_UNCONFIRMED")=="1":
        # Hold our stdout open while FFmpeg writes the clip. The recorder
        # only sees EOF after the output has closed and been fingerprinted.
        import hashlib
        import subprocess
        assert sys.argv[sys.argv.index("-progress")+1]=="pipe:1"
        subprocess.run([binary,*sys.argv[1:-1],"-frames:v","8",target],
                       stdout=subprocess.DEVNULL,check=True,timeout=5)
        with (home/"quick-unconfirmed.txt").open("x") as proof:
            print(target.name,target.stat().st_mtime_ns,hashlib.sha256(target.read_bytes()).hexdigest(),file=proof)
        sys.exit(0)
    sys.exit(1)
os.execv(binary,[str(binary),*sys.argv[1:]])
