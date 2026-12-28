"""One isolated X11 recording, from the options dialog to decoding the saved MP4."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile

if len(sys.argv) != 3:
    sys.exit("Usage: python3 verify_classic_x11.py /path/to/FlyPin.Save NEW_OUTPUT")
program = Path(sys.argv[1]).resolve(strict=True)
output = Path(sys.argv[2]).resolve()
if output.exists():
    sys.exit("Test output must be a fresh directory")
sample = Path(__file__).resolve().parents[2] / "assets/flypin.png"
with tempfile.TemporaryDirectory(prefix="flypin-record-") as home:
    environment = {key: value for key, value in os.environ.items()
                   if key not in {"DISPLAY", "WAYLAND_DISPLAY", "DBUS_SESSION_BUS_ADDRESS",
                                  "PULSE_SINK", "PULSE_SOURCE", "AVALONIA_SCREEN_SCALE_FACTORS"}
                   and not key.startswith("FLYPIN_")}
    environment.update(HOME=home, XDG_RUNTIME_DIR=home, XDG_CONFIG_HOME=home + "/config",
                       XDG_DATA_HOME=home + "/data", XDG_SESSION_TYPE="x11", FLYPIN_XVFB_TEST="1",
                       PULSE_SERVER="unix:" + home + "/no-audio")
    try:
        subprocess.run(["xvfb-run", "-a", "-s", "-screen 0 1440x900x24 -nolisten tcp",
                        "dbus-run-session", "--", program, "--x11-record-smoke", sample, output],
                       env=environment, check=True, timeout=95)
    finally:
        if (output / "failure.txt").is_file():
            print((output / "failure.txt").read_text(encoding="utf-8"), file=sys.stderr)

movie, = output.glob("*.mp4")
width, height = map(int, (output / "crop.txt").read_text().split())
if (width, height) != (320, 160):
    raise ValueError(f"Unexpected capture dimensions {width} x {height}")
raw = subprocess.check_output(["ffmpeg", "-v", "error", "-xerror", "-i", movie, "-an",
                               "-pix_fmt", "rgb24", "-f", "rawvideo", "-"], timeout=25)
size = width * height * 3
if not raw or len(raw) % size:
    raise ValueError("Bad video frame size")
segments = []
for i in range(0, len(raw), size):
    def pixel(x, y):
        j = i + (y * width + x) * 3
        return raw[j:j+3]
    r, g, b = pixel(160, 80)
    if max(pixel(12, 80)) > 60 or max(pixel(308, 80)) > 60:
        raise ValueError("Unexpected margins or crop")
    if g > 175 and max(r, b) < 70:
        color = "green"
    elif b > 175 and max(r, g) < 70:
        color = "blue"
    else:
        raise ValueError(f"Unexpected or paused frame {i // size}: {r} {g} {b}")
    if not segments or color != segments[-1][0]:
        segments.append([color, 0])
    segments[-1][1] += 1
if [name for name, _ in segments] != ["green", "blue"] or min(n for _, n in segments) < 3:
    raise ValueError(f"Expected exactly two retained segments, got {segments}")
print("PASS X11 crop, pause exclusion, resume, editor, MP4", segments)
