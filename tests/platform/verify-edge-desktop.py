"""Exercise an Edge-downloaded desktop ZIP after Shell extraction on an isolated Windows desktop."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import runpy
import sys
import time
import traceback
import zipfile

ROOT = Path(__file__).resolve().parents[2]
TESTS = ROOT / "tests"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("candidate", type=Path, help="local trusted candidate.json")
    parser.add_argument("directory", type=Path, help="contains edge/ download and shell/ extraction")
    parser.add_argument("cases", nargs="+", choices=("codes", "tables", "audio"))
    args = parser.parse_args()
    d = args.directory.resolve(strict=True)
    base = (ROOT / "artifacts/verification").resolve(strict=True)
    if not d.is_relative_to(base) or os.name != "nt" or not __debug__:
        raise ValueError("Requires a disposable folder in artifacts/verification on Windows with assertions")
    app = (d / "shell/浏览器 下载").resolve(strict=True)
    if not app.is_relative_to(d) or any((app / "env/data").glob("*")):
        raise ValueError("Need an isolated, empty app profile")
    src = json.loads(args.candidate.read_bytes())
    item, = [i for i in src["artifacts"] if i["path"].endswith("portable.zip")]
    archive = d / "edge/FlyPin-Windows-x64-portable.zip"
    with archive.open("rb") as z:
        if hashlib.file_digest(z, "sha256").hexdigest() != item["sha256"]:
            raise ValueError("Wrong download")
    def marked(path):
        if b"ZoneId=3" not in Path(str(path) + ":Zone.Identifier").read_bytes().splitlines():
            raise ValueError(f"Missing downloaded origin: {path.name}")
    marked(archive)
    # Refuse a stale or mixed extraction, including files added between tests.
    with zipfile.ZipFile(archive) as z:
        expected = {i.filename.replace(chr(92), "/"): i for i in z.infolist() if not i.is_dir()}
        files = {f.relative_to(app).as_posix(): f for f in app.rglob("*") if f.is_file()}
        if files.keys() != expected.keys():
            raise ValueError("Extra or missing extracted files")
        for name, path in files.items():
            marked(path)
            with z.open(expected[name]) as a, path.open("rb") as b:
                if hashlib.file_digest(a,"sha256").digest() != hashlib.file_digest(b,"sha256").digest():
                    raise ValueError(f"Damaged {name}")
    import pywintypes  # noqa: F401 - initialize before loading win32service
    sys.path.insert(0, str(ROOT / "prototypes/Recording"))
    from verify_windows_bundle import run_toolbar, verify_media
    run = runpy.run_path(str(TESTS / "check-pin-session.py"))["run_windows"]
    check_tables = runpy.run_path(str(ROOT / "prototypes/Save/verify_ocr_table.py"))["check"]
    ok = True
    for case in args.cases:
        group = d / ("offline-" + case)
        group.mkdir()
        output = group / "results"
        env = {k: v for k, v in os.environ.items()
               if not k.upper().startswith(("FLYPIN_", "DOTNET_", "COMPLUS_", "NODE_", "FFREPORT", "GITHUB_ACTIONS"))}
        env.update(PATH="", DOTNET_MULTILEVEL_LOOKUP="0", DOTNET_ROOT=str(group / "no-runtime"))
        for key in ("TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "HOME"):
            (group / key).mkdir()
            env[key] = str(group / key)
        result = dict(commit=src["commit"], archive=item, case=case, zone=3, system=sys.getwindowsversion()[:3],
                      files=len(files), desktop="private", sources="synthetic", passed=False)
        start = time.monotonic()
        try:
            if case == "audio":
                movie = run_toolbar(app, env, group, exe_name="FlyPin.exe")
                result["frames"] = verify_media(app / "env/bin/ffmpeg.exe", movie, env, group)
                result["tones_hz"] = [800, 1200]
            else:
                opt, fixture = ("--code-smoke", "codes") if case == "codes" else ("--table-smoke", "ocr")
                code = run([app / "FlyPin.exe", opt, TESTS / "fixtures" / fixture, output], env, group)
                if code:
                    failure = output / "failure.txt"
                    raise RuntimeError(failure.read_text(encoding="utf8") if failure.exists() else f"Exit {code}")
                if case == "tables":
                    check_tables(output)
                else:
                    lines = (output / "codes.txt").read_text(encoding="utf8").splitlines()
                    assert len(lines) == 9 and all(x.startswith("PASS ") for x in lines), lines
                    result["verified"] = lines
            for path in files.values():
                marked(path)
            assert not any((app / "env/data").glob("*"))
            result["passed"] = True
        except Exception:
            result["error"] = traceback.format_exc()
            ok = False
        result["seconds"] = round(time.monotonic()-start, 2)
        (group / "report.json").write_text(json.dumps(result, indent=2, ensure_ascii=False), encoding="utf8")
        print(json.dumps(result, ensure_ascii=False), flush=True)
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
