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
if os.getenv("FLYPIN_MAC_EMPTY_RESUME") == "1":
    assert os.getenv("MAC_CASES") == "capture-mac-bar-narrow"
    root = workspace / "artifacts/parity" / rid / "capture-mac-bar-narrow"
    if "ffv1" in sys.argv and target.match("pending-000001-*.part.mkv"):
        assert target.parent.parent.resolve() == root / "env/temp"
        assert target.parent.name.startswith(".FlyPin-") and not target.parent.is_symlink()
        assert not target.exists() and not target.is_symlink()
        # The first resume fails before a progress message or output file.
        # Reusing slot 1 after the user's explicit retry runs the real encoder.
        try:
            (root / "resume-eof").touch(exist_ok=False)
        except FileExistsError:
            (root / "resume-retry").touch(exist_ok=False)
        else:
            raise SystemExit(7)
elif "ffv1" in sys.argv and target.match("pending-*.part.mkv"):
    assert os.environ.get("FLYPIN_MAC_MULTI_ROUTE") == "encoderchange"
    case = "capture-mac-bar-narrow"
    if os.getenv("FLYPIN_MAC_PROMPT_INTERRUPT") == "1":
        assert os.getenv("FLYPIN_CHECK_INCREMENT") == "capture-retake"
        case = "capture-retake"
    root = workspace / "artifacts/parity" / rid / case
    assert target.parent.parent.resolve() == (root if os.getenv("FLYPIN_MAC_QUICK_LOSS") == "1" else root / "env/temp")
    assert target.parent.name.startswith(".FlyPin-") and not target.parent.is_symlink()
    (root / ("armed-" + target.name)).touch(exist_ok=False)
    signal.signal(signal.SIGALRM, signal.SIG_DFL)
    signal.setitimer(signal.ITIMER_REAL, 3.2)
if (os.getenv("FLYPIN_MAC_ENCODER_AUDIO")=="1" and os.getenv("FLYPIN_MAC_QUICK_LOSS")=="1"
        and "-i" in sys.argv and "ffv1" not in sys.argv):
    import subprocess
    from array import array
    root=workspace/"artifacts/parity"/rid/"capture-mac-bar-narrow"
    source=Path(sys.argv[sys.argv.index("-i")+1])
    if source.suffix==".mkv" and source.is_file() and source.resolve().is_relative_to(root):
        raw=subprocess.run([binary,"-nostdin","-v","error","-i",source,"-map","0:a:0",
            "-ar","48000","-ac","1","-f","s16le","pipe:1"],capture_output=True,timeout=10)
        audio=array("h",raw.stdout)
        spans=[i//240 for i in range(0,len(audio)-239,240) if max(map(abs,audio[i:i+240]))<400]
        with (root/"audio-stages.txt").open("a") as trace:
            print(source.suffix,source.name[:7],raw.returncode,len(audio),"quiet5ms",spans[:30],file=trace)
os.execv(binary, [str(binary), *sys.argv[1:]])
