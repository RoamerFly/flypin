"""Drive the ink branch of the Windows toolbar on a private synthetic desktop."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "prototypes" / "Recording"))
from verify_windows_bundle import run_toolbar


def check(app):
    env = {key: value for key, value in os.environ.items()
           if not key.upper().startswith(("DOTNET_", "FLYPIN_", "COMPLUS_"))}
    env.update(PATH="", DOTNET_MULTILEVEL_LOOKUP="0", FLYPIN_TEST_INK="1")
    with tempfile.TemporaryDirectory(prefix="FlyPin-画板-") as folder:
        movie = run_toolbar(app, env, Path(folder))
        image = subprocess.check_output([
            app / "env/bin/ffmpeg.exe", "-nostdin", "-v", "error", "-i", movie,
            "-frames:v", "1", "-an", "-pix_fmt", "rgb24", "-f", "rawvideo", "-"
        ], timeout=15, env=env)
        def pixel(x, y):
            pos = (320 * y + x) * 3
            return tuple(image[pos:pos + 3])
        def red(x, y):
            r, g, b = pixel(x, y)
            return r > 150 and r > g + 65 and r > b + 65
        if (len(image) != 320 * 160 * 3 or not red(100, 30) or not red(40, 80)
                or not red(240, 75) or not red(165, 125)):
            raise RuntimeError("Rectangle not present in the recorded frame")
        r, g, b = pixel(145, 73)
        if g < 90 or r > 45 or b > 45:
            raise RuntimeError("The board reference background leaked into the recording")
        print("PASS Windows private ink board, undo/redo, four rectangle edges and transparent interior")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True))
