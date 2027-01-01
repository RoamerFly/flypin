"""Check only the requested presentation cues using a private Windows desktop."""
import os
import subprocess
import sys
import tempfile
from pathlib import Path

import pywintypes  # noqa: F401 load pywin32 before opening the isolated desktop

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "prototypes/Recording"))
from verify_windows_bundle import run_toolbar


def check(app):
    with tempfile.TemporaryDirectory(prefix="FlyPin 提示 ") as temp:
        root = Path(temp)
        env = dict(os.environ, FLYPIN_TEST_CUES="1", APPDATA=temp, LOCALAPPDATA=temp)
        movie = run_toolbar(app, env, root)
        rgb = subprocess.check_output([app / "env/bin/ffmpeg.exe", "-nostdin", "-v", "error",
            "-i", movie, "-an", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"], timeout=15)
        stride = 320 * 160 * 3
        count, remainder = divmod(len(rgb), stride)
        assert count >= 17 and not remainder, (count, remainder)

        def colors(i, left, top, right, bottom):
            for y in range(top, bottom):
                for x in range(left, right):
                    offset = i * stride + (320 * y + x) * 3
                    yield rgb[offset:offset + 3]

        ring = [i for i in range(count) if sum(r > 165 and g > 135 and b < 130
                for r, g, b in colors(i, 81, 51, 119, 89)) > 25]
        cap = [i for i in range(count) if sum(min(pixel) > 148
               for pixel in colors(i, 90, 116, 230, 156)) > 12]
        assert ring == list(range(6)) and cap == list(range(15)), (ring, cap)
        assert all(any(r > 155 and g < 100 for r, g, _ in colors(i, 60, 22, 67, 29))
                   for i in [0, 6, 15]), "Existing stroke lost"
        print("PASS private Windows recording, 2x crop, click frames 0-5, shortcut 0-14, persistent ink")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve())
