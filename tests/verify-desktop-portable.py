"""Check one trusted local Windows desktop ZIP using synthetic media on a private desktop."""
import argparse
import json
import os
from pathlib import Path, PureWindowsPath
import shutil
import subprocess as sp
import sys
import tempfile
from zipfile import ZipFile

TESTS = Path(__file__).resolve().parent
sys.path.insert(0, str(TESTS.parent / "prototypes" / "Recording"))
from verify_windows_bundle import MARKER, marker, run_toolbar, verify_media


def reserved(part):
    if hasattr(os.path, "isreserved"):
        return os.path.isreserved(part)
    return PureWindowsPath(part).is_reserved()


def unpack(archive, app):
    # Set the zone on a disposable copy only. ZipFile does not propagate NTFS streams.
    marker(archive).write_bytes(MARKER)
    paths = set()
    files = []
    with ZipFile(archive) as bundle:
        for entry in bundle.infolist():
            name = entry.filename.replace("\\", "/").rstrip("/")
            relative = PureWindowsPath(name)
            if (relative.anchor or not relative.parts or relative in paths or
                    any(not part or part in (".", "..") or part.endswith((" ", ".")) or
                        any(ch in '<>:"|?*' or ord(ch) < 32 for ch in part) or
                        reserved(part) for part in name.split("/"))):
                raise ValueError(f"Invalid ZIP member: {entry.filename!r}")
            paths.add(relative)
            destination = app.joinpath(*relative.parts)
            if relative == PureWindowsPath("env/data") or PureWindowsPath("env/data") in relative.parents:
                if not (entry.is_dir() and relative == PureWindowsPath("env/data")):
                    raise ValueError("Packaged application contains profile data")
            if entry.is_dir():
                destination.mkdir(parents=True, exist_ok=True)
                continue
            destination.parent.mkdir(parents=True, exist_ok=True)
            with bundle.open(entry) as source, destination.open("xb") as output:
                shutil.copyfileobj(source, output)
            marker(destination).write_bytes(MARKER)
            files.append(destination)
    for asset in (
        "FlyPin.exe", "FlyPin.Save.dll", "FlyPin.Save.deps.json", "FlyPin.Save.runtimeconfig.json",
        "coreclr.dll", "env/bin/node.exe", "env/ocr/ocr.cjs", "env/bin/ffmpeg.exe",
        "env/recorder/FlyPin.Recording.exe", "env/recorder/NAudio.Core.dll", "env/recorder/NAudio.Wasapi.dll",
        "env/notices/FlyPin/LICENSE", "env/notices/FlyPin/TRADEMARKS.md",
        "env/notices/FlyPin/COMMERCIAL.md", "env/notices/FlyPin/THIRD_PARTY_NOTICES.md",
    ):
        if (app / asset).stat().st_size <= 0:
            raise ValueError(f"Empty component: {asset}")
    config = json.loads((app / "FlyPin.Save.runtimeconfig.json").read_bytes())
    if config["runtimeOptions"]["tfm"] != "net10.0" or (app / "FlyPin.Save.exe").exists():
        raise ValueError("Expected a renamed .NET 10 apphost with FlyPin.Save.dll")
    print("PASS Windows desktop ZIP, empty user profile and marked files", len(files))
    return files


def check_ocr(app, env, root):
    # One invocation of the packaged worker, using the synthetic large-line fixture.
    samples = TESTS / "fixtures" / "ocr"
    result = sp.run(
        [app / "env/bin/node.exe", app / "env/ocr/ocr.cjs", samples / "large-line-2x.png",
         "", samples / "large-line.png", "rows"],
        env=env, cwd=root, capture_output=True, timeout=45, stdin=sp.DEVNULL,
        creationflags=sp.CREATE_NO_WINDOW,
    )
    if result.returncode:
        raise RuntimeError(result.stderr.decode("utf-8", "replace")[:500])
    data = json.loads(result.stdout)
    row, = data["boxes"]
    if not (data["nativeSize"] and row["text"].strip().replace(" ", "") == "截图验证"
            and 0 <= row["x0"] <= 40 < 310 <= row["x1"] <= 480 and 0 <= row["y0"] < row["y1"] <= 120):
        raise RuntimeError("Packaged offline OCR returned unexpected text or bounds")
    print("PASS bundled Node OCR, synthetic Chinese text and original coordinates")


def verify(source):
    import pywintypes  # Initialize pywin32 before loading its private desktop bindings.

    with tempfile.TemporaryDirectory(prefix="FlyPin 下载验证 ") as folder:
        root = Path(folder)
        app = root / "完整解压 便携版"
        archive = root / "模拟下载.zip"
        shutil.copyfile(source, archive)
        files = unpack(archive, app)
        env = {key: value for key, value in os.environ.items() if not key.upper().startswith(
            ("FLYPIN_", "DOTNET_", "COMPLUS_", "NODE_", "FFREPORT", "GITHUB_ACTIONS"))}
        env.update(PATH="", DOTNET_MULTILEVEL_LOOKUP="0", DOTNET_ROOT=str(root / "no-runtime"))
        for key in ("TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "HOME"):
            location = root / key
            location.mkdir()
            env[key] = str(location)
        check_ocr(app, env, root)
        # --win-record-smoke uses a generated frame plus two artificial audio
        # sources. No SendInput, input-desktop switch or device enumeration.
        movie = run_toolbar(app, env, root, exe_name="FlyPin.exe")
        count = verify_media(app / "env/bin/ffmpeg.exe", movie, env, root)
        print("PASS FlyPin.exe private toolbar, pause/resume, green frames and 800/1200 Hz tones", count)
        if marker(archive).read_bytes() != MARKER or any(marker(file).read_bytes() != MARKER for file in files):
            raise RuntimeError("A simulated download marker was removed")
        if any((app / "env/data").glob("*")):
            raise RuntimeError("Synthetic recording wrote into the shipped user profile")
        print("PASS Internet zone markers retained and application profile untouched")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("zip", type=Path)
    options = parser.parse_args()
    if os.name != "nt":
        parser.error("Requires Windows, pywin32 and NTFS")
    verify(options.zip.resolve(strict=True))
