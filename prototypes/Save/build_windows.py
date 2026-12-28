"""Stage a complete Windows desktop ZIP from clean self-contained builds and pinned local assets."""
import argparse
import json
from pathlib import Path
import re
import shutil
import tempfile
from zipfile import ZipFile, ZIP_DEFLATED

from check_publish import inspect
from package_notices import collect, require
from stage_ocr import stage
from windows_payload import RID, runtime_entries

def package(desktop, recorder, runtime, archives, cache, output, version):
    require(__debug__, "Python assertions must be enabled")
    require(re.fullmatch(r"\d+\.\d+\.\d+", version), "Three numeric version components required")
    for base in (desktop, recorder):
        require(not (base/"env").exists(), "Start with a clean publish, without application data")
        require(not any(p.is_symlink() or getattr(p, "is_junction", lambda: False)() for p in base.rglob("*")),
                "Linked files are not supported")

    output.mkdir(parents=True, exist_ok=True)
    final = output/f"FlyPin-Desktop-{version}-Windows-x64-portable.zip"
    if final.exists():
        raise FileExistsError(final)
    with tempfile.TemporaryDirectory(dir=output, prefix="stage-") as work:
        app = Path(work)/"FlyPin"
        shutil.copytree(desktop, app, ignore=shutil.ignore_patterns("*.pdb"))
        stage(app, RID, archives, runtime/"ocr")
        env = app/"env"
        shutil.copytree(recorder, env/"recorder", ignore=shutil.ignore_patterns("*.pdb"))
        for name in ("bin/ffmpeg.exe", "licenses/FFmpeg-LICENSE.txt"):
            shutil.copyfile(runtime/name, env/name)
        notices = env/"notices"
        notices.mkdir()
        collect(app, cache, notices, windows_recording=True)
        inspect(app, RID)
        (app/"FlyPin.Save.exe").rename(app/"FlyPin.exe")
        entries = runtime_entries(app, version)
        (env/"runtime-manifest.json").write_text(
            json.dumps(dict(version=1, rid=RID, files=entries), ensure_ascii=False, indent=2) + "\n",
            encoding="utf-8", newline="\n")
        tmp = Path(work)/final.name
        with ZipFile(tmp, "x", ZIP_DEFLATED, compresslevel=3) as archive:
            for path in sorted(app.rglob("*")):
                if not path.is_file():
                    continue
                relative = path.relative_to(app).as_posix()
                if relative.startswith("env/"):
                    require(relative.startswith(("env/bin/", "env/ocr/", "env/recorder/", "env/licenses/", "env/notices/"))
                            or relative == "env/runtime-manifest.json", relative)
                archive.write(path, relative)
        tmp.rename(final)
    print("PASS Windows desktop ZIP", len(entries), "repairable files", final)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("desktop", "recorder", "runtime", "archives", "cache", "output"):
        parser.add_argument(name, type=Path)
    parser.add_argument("version")
    package(**vars(parser.parse_args()))
