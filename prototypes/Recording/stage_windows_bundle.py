"""Build and exercise a local Windows prototype from clean self-contained publishes."""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


def stage(desktop, recorder, runtime, cache, output):
    sources = [p.resolve(strict=True) for p in (desktop, recorder, runtime, cache)]
    output = output.resolve()
    if output.exists() or any(output.is_relative_to(p) for p in sources):
        raise ValueError("Choose a new output directory outside all inputs")
    scripts = Path(__file__).resolve().parent
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
        app = Path(tmp) / "FlyPin"
        shutil.copytree(desktop, app)
        shutil.copytree(recorder, app / "env/recorder")
        for name in ("bin/ffmpeg.exe", "licenses/FFmpeg-LICENSE.txt"):
            target = app / "env" / name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(runtime / name, target)
        save = scripts.parent / "Save"
        notices = [save / "package_notices.py", app, cache, "--windows-recording"]
        for args in (
            notices,
            [*notices, "--verify"],
            [save / "check_publish.py", app, "win-x64"],
            [scripts / "verify_windows_bundle.py", app],
        ):
            subprocess.run([sys.executable, "-X", "utf8", *args], check=True)
        app.rename(output)
    print(f"PASS local prototype {output}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("desktop", "recorder", "runtime", "cache", "output"):
        parser.add_argument(name, type=Path)
    if os.name != "nt":
        parser.error("Requires Windows")
    stage(**vars(parser.parse_args()))
