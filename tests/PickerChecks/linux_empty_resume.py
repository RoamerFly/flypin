#!/usr/bin/python3 -I
"""Fail only the first attempt to open segment two in a private Linux session."""
from pathlib import Path
import os
import sys


base = Path(__file__).resolve().parent
binary = base / "ffmpeg-original"
assert binary.is_file() and not binary.is_symlink()
output = Path(sys.argv[-1])
if (os.getenv("FLYPIN_EMPTY_RESUME") == "1" and "ffv1" in sys.argv and
        output.match("pending-000001-*.part.mkv")):
    workspace = Path(os.environ["GITHUB_WORKSPACE"])
    assert os.environ["RUNNER_ENVIRONMENT"] == "github-hosted" and os.environ["GITHUB_ACTIONS"] == "true"
    assert os.environ["FLYPIN_CHECK_INCREMENT"] == "capture-retake"
    assert base == workspace / "artifacts/checks/bin/FlyPin.Save/release/env/bin"
    x11 = "x11grab" in sys.argv
    if x11:
        assert os.environ["FLYPIN_XVFB"] == "1" and "xvfb-run." in os.environ["XAUTHORITY"]
    else:
        assert os.environ["WAYLAND_DISPLAY"] == "flypin-check" and not os.getenv("DISPLAY")
        assert "rawvideo" in sys.argv and any(a.startswith("unix:") for a in sys.argv)
    root = workspace / "artifacts/parity" / ("x11" if x11 else "wayland") / "capture-retake"
    assert output.parent.name.startswith(".FlyPin-") and output.parent.parent == root / "env/temp"
    assert output.resolve() == output and not output.exists()
    marker = root / "empty-resume.txt"
    if not marker.exists():
        if os.getenv("FLYPIN_UNCONFIRMED") == "1":
            # Write a complete, decodable take while simulating a lost
            # progress pipe. The editor may only use acknowledged clips.
            assert x11 and "pipe:1" in sys.argv
            marker.write_text("pending")
            # Keep stdout open until the encoder exits. Closing it in this
            # launcher would signal EOF before FFmpeg even starts writing.
            args=sys.argv[1:-1]
            args[args.index("-progress")+1]=os.devnull
            os.execv(binary,[str(binary),*args,"-frames:v","8",sys.argv[-1]])
        with marker.open("x") as note:
            note.write("zero" if x11 else "eof")
        if x11:
            output.touch(exist_ok=False)
            print("frame=0\nprogress=end", flush=True)
        sys.exit(1)
os.execv(binary, [str(binary), *sys.argv[1:]])
